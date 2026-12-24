using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using MCEMonitor.Languages;
using NetMonitor.Service.Models;
using System.Text.Json;

namespace NetMonitor.Service.Web
{
    public static class WebHandler
    {
        public static string BuildNetPage(NetMonitorEngine engine, NetMonitorSettings settings, string publicHost = "localhost", bool https = false)
        {
            try
            {
                var active = engine.GetActiveIntrusions();
                var blocked = engine.GetBlockedIps();
                var history = engine.GetAlerts();
                var audit = engine.GetAuditHistory();

                // ⚠ lookupUrl doit être déclaré ici (utilisé partout en dessous)
                string lookupUrl = string.IsNullOrWhiteSpace(settings.IpLookupUrl)
                    ? "https://www.abuseipdb.com/check/{ip}"
                    : settings.IpLookupUrl;

                // --- Tableau 1 : Intrusions Actives (groupées par IP) ---
                var activeRows = new System.Text.StringBuilder();
                if (active.Count > 0)
                {
                    var grouped = active
                        .Where(a => !string.IsNullOrWhiteSpace(a.RemoteIp))
                        .GroupBy(a => a.RemoteIp!)
                    .Select(g =>
                    {
                        var mostSevere = g.OrderByDescending(x => (int)x.Severity).First();
                        var mostRecent = g.OrderByDescending(x => x.Timestamp).First();

                        string detectorList = string.Join(", ",
                            g.Select(x => x.Source).Distinct().OrderBy(x => x));

                        return new
                        {
                            Ip              = g.Key,
                            Count           = g.Count(),
                            Severity        = mostSevere.Severity,
                            Detectors       = detectorList,
                            FirstSeen       = g.Min(x => x.Timestamp),
                            LastSeen        = g.Max(x => x.Timestamp),
                            Message         = mostRecent.Message,
                            Pid             = mostRecent.Pid,
                            ProcessPath     = mostRecent.ProcessPath,
                            // Nom seul pour la colonne : le chemin complet tient dans
                            // l'infobulle. Sans ça, la ligne serait illisible.
                            ProcessName     = string.IsNullOrWhiteSpace(mostRecent.ProcessPath)
                                                ? ""
                                                : System.IO.Path.GetFileName(mostRecent.ProcessPath),
                            TrustReason     = mostRecent.TrustReason,
                            Country         = mostRecent.Country,
                            CountryCode     = mostRecent.CountryCode,
                            Isp             = mostRecent.Isp,
                            Org             = mostRecent.Org,            
                            ReverseDns      = mostRecent.ReverseDns,                              
                            IsKnownScanner  = g.Any(x => x.IsKnownScanner),
                            IsOutbound      = mostRecent.IsOutbound,
                            Origin          = mostRecent.Origin,
                            Voie            = string.IsNullOrWhiteSpace(mostRecent.Voie)
                                                ? NetMonitorEngine.VoieDepuisMessage(mostRecent.Message) : mostRecent.Voie,
                            IpsumNiveau     = engine.GetIpsumLevel(g.Key)
                        };
                    })
                        .OrderByDescending(x => (int)x.Severity)
                        .ThenByDescending(x => x.Count)
                        .ThenByDescending(x => x.LastSeen)
                        .Take(50)
                        .ToList();

                    foreach (var item in grouped)
                    {
                        string sevClass    = SeverityToCssClass(item.Severity.ToString());
                        string badgeText   = item.Severity.ToString();
                        string originClass = "origin-" + OriginToCssClass(item.Origin.ToString());
                        string originText  = OriginToDisplay(item.Origin.ToString());

                        string ipEnc = WebUtility.HtmlEncode(item.Ip);

                        string countClass = item.Count >= 10 ? "c10" :
                                            item.Count >= 5  ? "c5"  :
                                            item.Count >= 2  ? "c2"  : "c1";

                        // Bouton Safe ? (uniquement pour les alertes ToCheck)
                        string safeBtn = "";
                        if (item.Severity == Severity.ToCheck)
                        {
                            safeBtn = $" <button type='button' class='safe-btn' " +
                                      $"onclick=\"event.stopPropagation(); markSafe('{ipEnc}')\" " +
                                      $"title='Marquer comme Safe (liste Microsoft vérifiée)'>Safe ?</button>";
                        }

                        // Effacer la ligne : sans blocage ni whitelist, elle reviendra si
                        // l'intrusion se reproduit.
                        safeBtn += $" <button type='button' class='ignore-btn' " +
                                   $"onclick=\"event.stopPropagation(); markIgnore('{ipEnc}')\" " +
                                   $"title='Retirer cette ligne du tableau (elle reviendra si l intrusion se reproduit)'>×</button>";

                        activeRows.Append($@"<tr class='selectable' onclick=""rowClick(this, 'active-sel')"">
                            {BuildTrafficCell(item.IsOutbound)}
                            <td style='width:30px;text-align:center'><input type='radio' name='active-sel' value='{ipEnc}'></td>
                            <td data-sort='{item.LastSeen:yyyyMMddHHmmss}' title='Premiere : {item.FirstSeen:dd/MM HH:mm:ss} | Derniere : {item.LastSeen:dd/MM HH:mm:ss}'>{item.LastSeen:dd/MM HH:mm:ss}</td>
                            <td class='count-cell'><span class='count-badge {countClass}' title='{item.Count} alertes'>{item.Count}</span></td>
                            <td><span class='badge {sevClass}'>{WebUtility.HtmlEncode(badgeText)}</span>{safeBtn}</td>
                            <td><span class='badge {originClass}'>{WebUtility.HtmlEncode(originText)}</span></td>
                            <td>{WebUtility.HtmlEncode(item.Detectors)}</td>
                            <td title='{WebUtility.HtmlEncode(item.ProcessPath ?? "")}'>{WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(item.ProcessName) ? "—" : item.ProcessName)}</td>
                            <td title='{WebUtility.HtmlEncode(item.ReverseDns ?? "")}'>{ipEnc}</td>
                            <td>{WebUtility.HtmlEncode(FormatCountry(item.Country, item.CountryCode))}</td>
                            <td>{WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(item.Isp) ? "-" : item.Isp)}</td>
                            <td>{WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(item.Org) ? "-" : item.Org)}</td>
                            {BuildPastillesCell(item.IpsumNiveau, engine.VoiesDe(item.Ip), item.Severity.ToString())}
                            <td class='info-cell'>{BuildIpInfoLink(item.Ip, lookupUrl)}</td>                           
                            <td>{WebUtility.HtmlEncode(item.Message)}</td>
                        </tr>");
                    }

                    foreach (var a in active.Where(x => string.IsNullOrWhiteSpace(x.RemoteIp))
                                            .OrderByDescending(x => x.Timestamp).Take(20))
                    {
                        string sevClass  = SeverityToCssClass(a.Severity.ToString());
                        string badgeText = a.Severity.ToString();

                        activeRows.Append($@"<tr>
                            <td></td>
                            <td></td>
                            <td data-sort='{a.Timestamp:yyyyMMddHHmmss}'>{a.Timestamp:dd/MM HH:mm:ss}</td>
                            <td class='count-cell'><span class='count-badge c1'>-</span></td>
                            <td><span class='badge {sevClass}'>{WebUtility.HtmlEncode(badgeText)}</span></td>
                            <td><span class='badge origin-unknown'>—</span></td>
                            <td>{WebUtility.HtmlEncode(a.Source)}</td>
                            <td>—</td>
                            <td></td>
                            <td></td>
                            <td></td>
                            <td></td>
                            <td></td>
                            <td></td>
                            <td></td>
                            <td></td>
                            <td>[PID {a.Pid}] {WebUtility.HtmlEncode(a.Message)}</td>
                        </tr>");
                    }
                }
                else
                {
                    activeRows.Append("<tr><td colspan='17' style='text-align:center;color:#888;padding:20px'>Aucune intrusion active</td></tr>");
                }

                // --- Tableau 1bis : Processus en attente d'examen ---
                var pendingRows = new System.Text.StringBuilder();
                var pending = engine.GetPendingProcesses();
                if (pending.Count > 0)
                {
                    foreach (var p in pending
                        .OrderByDescending(x => (int)x.Severity)
                        .ThenByDescending(x => x.Count)
                        .Take(100))
                    {
                        string sevClass = SeverityToCssClass(p.Severity.ToString());

                        string pathEnc = WebUtility.HtmlEncode(p.ProcessPath);
                        string pathJs = WebUtility.HtmlEncode(p.ProcessPath.Replace("'", "\\'"));
                        string remote = $"{p.RemoteIp}:{p.RemotePort}";

                        pendingRows.Append($@"<tr class='selectable' onclick=""rowClick(this, 'pending-sel')"">
                            {BuildTrafficCell(false)}
                            <td style='width:30px;text-align:center'><input type='radio' name='pending-sel' value='{pathEnc}'></td>
                            <td data-sort='{p.LastSeen.ToLocalTime():yyyyMMddHHmmss}'>{p.LastSeen.ToLocalTime():dd/MM HH:mm:ss}</td>
                            <td><span class='badge {sevClass}'>{p.Severity}</span></td>
                            <td><span class='badge {OriginToCssClass(p.Origin.ToString())}'>{WebUtility.HtmlEncode(OriginToDisplay(p.Origin.ToString()))}</span></td>
                            <td>{WebUtility.HtmlEncode(p.Detector ?? "-")}</td>
                            <td>{p.Pid}</td>
                            <td>{WebUtility.HtmlEncode(p.ProcessName)}</td>
                            <td class='info-cell'>{BuildProcessInfoLink(p.ProcessName)}</td>
                            <td title='{pathEnc}'>{WebUtility.HtmlEncode(Truncate(p.ProcessPath, 60))}</td>
                            <td title='{WebUtility.HtmlEncode(p.TrustReason ?? "")}'>{WebUtility.HtmlEncode(Truncate(p.TrustReason, 40))}</td>
                            <td>{WebUtility.HtmlEncode(remote)}</td>
                            <td class='count-cell'><span class='count-badge {(p.Count >= 10 ? "c10" : p.Count >= 5 ? "c5" : p.Count >= 2 ? "c2" : "c1")}'>{p.Count}</span></td>
                            <td style='text-align:center'>
                                <button type='button' class='action-btn danger' style='padding:2px 8px;font-size:11px'
                                        onclick=""event.stopPropagation(); dismissPending('{pathJs}')"">✖</button>
                            </td>
                        </tr>");
                    }
                }
                else
                {
                    pendingRows.Append("<tr><td colspan='14' style='text-align:center;color:#888;padding:20px'>Aucun processus en attente</td></tr>");
                }

                // --- Tableau 2 : IP Bloquées ---
                var blockedRows = new System.Text.StringBuilder();
                if (blocked.Count > 0)
                {
                    foreach (var b in blocked.OrderByDescending(x => x.BlockedAt).Take(200))
                    {
                        string ipEnc = WebUtility.HtmlEncode(b.Ip);

                        string sevClass  = SeverityToCssClass(b.Severity);
                        string badgeText = b.Severity ?? "-";

                        string originClass = "origin-" + OriginToCssClass(b.Origin.ToString());
                        string originText  = OriginToDisplay(b.Origin.ToString());

                        string typeLabel = b.IsProcess ? "Processus" : "IP";
                        string display = b.IsProcess ? (b.ProcessPath ?? b.Ip) : b.Ip;
                        string displayEnc = WebUtility.HtmlEncode(display);
                        string infoCell = b.IsProcess ? "" : BuildIpInfoLink(b.Ip, lookupUrl);
                        string pastilles = BuildPastillesCell(
                            b.IsProcess ? -1 : engine.GetIpsumLevel(b.Ip),
                            b.IsProcess ? new List<string>() : engine.VoiesDe(b.Ip), b.Severity);

                        // ⚠ 1. Déclarations AVANT le Append
                        string manualLock = b.ManualSeverity.HasValue
                            ? "<span class='manual-lock' title='Sévérité forcée manuellement" +
                              (b.ManualSeveritySetAt.HasValue
                                  ? $" le {b.ManualSeveritySetAt.Value.ToLocalTime():dd/MM/yyyy HH:mm}"
                                  : "") +
                              "'>🔒</span>"
                            : "";

                        // ⚠ 2. Append APRÈS les déclarations
                            blockedRows.Append($@"<tr class='selectable' onclick=""rowClick(this, 'blocked-sel')"" data-isp='{WebUtility.HtmlEncode(b.Isp ?? "")}' data-org='{WebUtility.HtmlEncode(b.Org ?? "")}' data-rdns='{WebUtility.HtmlEncode(b.ReverseDns ?? "")}' data-type='{(b.IsProcess ? "Processus" : "IP")}' data-sev='{WebUtility.HtmlEncode(badgeText)}' data-origin='{WebUtility.HtmlEncode(OriginToDisplay(b.Origin.ToString()))}'>
                            {BuildTrafficCell(b.IsOutbound)}
                            <td style='width:30px;text-align:center'><input type='radio' name='blocked-sel' value='{ipEnc}'></td>
                            <td data-sort='{b.BlockedAt.ToLocalTime():yyyyMMddHHmmss}'>{b.BlockedAt.ToLocalTime():dd/MM HH:mm:ss}</td>
                            <td>{typeLabel}</td>
                            <td title='{displayEnc}'><b>{WebUtility.HtmlEncode(Truncate(display, 60))}</b></td>
                            <td>{WebUtility.HtmlEncode(FormatCountry(b.Country, b.CountryCode))}</td>
                            <td>{WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(b.Isp) ? "-" : b.Isp)}</td>
                            <td>{WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(b.Org) ? "-" : b.Org)}</td>
                            <td title='{WebUtility.HtmlEncode(b.ReverseDns ?? "")}'>{WebUtility.HtmlEncode(Truncate(b.ReverseDns, 40))}</td>
                            {pastilles}
                            <td class='info-cell'>{infoCell}</td>
                            <td><span class='badge {sevClass}'>{WebUtility.HtmlEncode(badgeText)}</span>{manualLock}</td>
                            <td><span class='badge {originClass}'>{WebUtility.HtmlEncode(originText)}</span></td>
                            <td>{WebUtility.HtmlEncode(b.Source)}</td>
                            <td>{WebUtility.HtmlEncode(b.Message)}</td>
                        </tr>");
                    }
                }
                else blockedRows.Append("<tr><td colspan='17' style='text-align:center;color:#888;padding:20px'>Aucune IP bloquée</td></tr>");

                // --- Tableau 3 : Historique (enrichi) ---
                var historyRows = new System.Text.StringBuilder();
                if (history.Count > 0)
                {
                    foreach (var h in history.OrderByDescending(x => x.Timestamp).Take(100))
                    {
                        string sevClass  = SeverityToCssClass(h.Severity.ToString());
                        string badgeText = h.Severity.ToString();

                        string originClass = "origin-" + OriginToCssClass(h.Origin.ToString());
                        string originText  = OriginToDisplay(h.Origin.ToString());

                        string detailsText = string.IsNullOrWhiteSpace(h.Details)
                            ? "-"
                            : (h.Details.Length > 120 ? h.Details.Substring(0, 117) + "…" : h.Details);

                        string detailsTitle = WebUtility.HtmlEncode(h.Details ?? "");

                        historyRows.Append($@"<tr>
                            {BuildTrafficCell(h.IsOutbound)}
                            <td data-sort='{h.Timestamp:yyyyMMddHHmmss}'>{h.Timestamp:dd/MM HH:mm:ss}</td>
                            <td><span class='badge {sevClass}'>{WebUtility.HtmlEncode(badgeText)}</span></td>
                            <td><span class='badge {originClass}'>{WebUtility.HtmlEncode(originText)}</span></td>
                            <td>{WebUtility.HtmlEncode(h.Source)}</td>
                            <td title='{WebUtility.HtmlEncode(h.ReverseDns ?? "")}'>{WebUtility.HtmlEncode(h.RemoteIp ?? "")}</td>
                            <td>{WebUtility.HtmlEncode(FormatCountry(h.Country, h.CountryCode))}</td>  
                            <td>{WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(h.Isp) ? "-" : h.Isp)}</td>
                            <td>{WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(h.Org) ? "-" : h.Org)}</td>                         
                            {BuildPastillesCell(engine.GetIpsumLevel(h.RemoteIp), engine.VoiesDe(h.RemoteIp), h.Severity.ToString())}
                            <td class='info-cell'>{BuildIpInfoLink(h.RemoteIp, lookupUrl)}</td>
                            <td>{h.RemotePort}</td>
                            <td>{h.LocalPort}</td>
                            <td>{WebUtility.HtmlEncode(h.ProcessName ?? "-")}</td>
                            <td title='{detailsTitle}'>{WebUtility.HtmlEncode(detailsText)}</td>
                        </tr>");
                    }
                }
                else
                {
                    historyRows.Append("<tr><td colspan='17' style='text-align:center;color:#888;padding:20px'>Historique vide</td></tr>");
                }

                // --- Tableau 4 : Audit (groupé) ---
                var auditRows = new System.Text.StringBuilder();
                var auditGrouped = engine.GetAuditHistoryGrouped()
                    .OrderByDescending(a => a.Count)
                    .ThenByDescending(a => a.LastSeen)
                    .ToList();

                if (auditGrouped.Count > 0)
                {
                    foreach (var a in auditGrouped)
                    {
                        string sevClass    = SeverityToCssClass(a.Severity.ToString());
                        string badgeText   = a.Severity.ToString();
                        string originClass = "origin-" + OriginToCssClass(a.Origin.ToString());
                        string originText  = OriginToDisplay(a.Origin.ToString());

                        string countClass = a.Count >= 10 ? "c10" :
                                            a.Count >= 5  ? "c5"  :
                                            a.Count >= 2  ? "c2"  : "c1";

                        string detailsText = string.IsNullOrWhiteSpace(a.Details)
                            ? "-"
                            : (a.Details.Length > 120 ? a.Details.Substring(0, 117) + "…" : a.Details);
                        string detailsTitle = WebUtility.HtmlEncode(a.Details ?? "");

                        auditRows.Append($@"<tr>
                            {BuildTrafficCell(a.IsOutbound)}
                            <td data-sort='{a.FirstSeen.ToLocalTime():yyyyMMddHHmmss}'>{a.FirstSeen.ToLocalTime():dd/MM HH:mm:ss}</td>
                            <td data-sort='{a.LastSeen.ToLocalTime():yyyyMMddHHmmss}'>{a.LastSeen.ToLocalTime():dd/MM HH:mm:ss}</td>
                            <td class='count-cell'><span class='count-badge green {countClass}' title='{a.Count} occurrence(s)'>{a.Count}</span></td>
                            <td><span class='badge {sevClass}'>{WebUtility.HtmlEncode(badgeText)}</span></td>
                            <td><span class='badge {originClass}'>{WebUtility.HtmlEncode(originText)}</span></td>
                            <td>{WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(a.TrustedListEffective) ? "-" : a.TrustedListEffective)}</td>
                            <td>{WebUtility.HtmlEncode(a.Source)}</td>
                            <td title='{WebUtility.HtmlEncode(a.ReverseDns ?? "")}'>{WebUtility.HtmlEncode(a.RemoteIp ?? "")}</td>
                            <td>{WebUtility.HtmlEncode(FormatCountry(a.Country, a.CountryCode))}</td>
                            <td>{WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(a.Isp) ? "-" : a.Isp)}</td>
                            <td>{WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(a.Org) ? "-" : a.Org)}</td>                         
                            {BuildPastillesCell(engine.GetIpsumLevel(a.RemoteIp), engine.VoiesDe(a.RemoteIp), a.Severity.ToString())}
                            <td class='info-cell'>{BuildIpInfoLink(a.RemoteIp, lookupUrl)}</td>
                            <td>{a.RemotePort}</td>
                            <td>{a.LocalPort}</td>
                            <td>{a.Pid}</td>
                            <td>{WebUtility.HtmlEncode(a.ProcessName ?? "-")}</td>
                            <td title='{WebUtility.HtmlEncode(a.ProcessPath ?? "")}'>{WebUtility.HtmlEncode(Truncate(a.ProcessPath, 60))}</td>
                            <td title='{WebUtility.HtmlEncode(a.TrustReason ?? "")}'>{WebUtility.HtmlEncode(Truncate(a.TrustReason, 40))}</td>
                            <td title='{detailsTitle}'>{WebUtility.HtmlEncode(detailsText)}</td>
                        </tr>");
                    }
                }
                else
                {
                    auditRows.Append("<tr><td colspan='23' style='text-align:center;color:#888;padding:20px'>Aucune alerte ignorée</td></tr>");
                }

                 // --- Tableau 5 : tentatives sur IP bloquée ---
                var blockedRetriesRows = new System.Text.StringBuilder();  
                var blockedRetries = engine.GetBlockedIpRetries();
                if (blockedRetries.Count > 0)
                {
                    // Dictionnaire pour récupérer la sévérité des IPs bloquées.
                    // GroupBy : un processus bloqué peut avoir plusieurs entrées de même
                    // nom, et ToDictionary lèverait « An item with the same key has
                    // already been added » — l'exception cassait toute la page.
                    var blockedDict = blocked
                        .GroupBy(b => b.Ip, StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(g => g.Key,
                                      g => g.OrderByDescending(b => b.BlockedAt).First(),
                                      StringComparer.OrdinalIgnoreCase);

                    foreach (var r in blockedRetries.Take(100))
                    {
                        string ipEnc = WebUtility.HtmlEncode(r.Ip);
                        string countClass = r.RetryCount >= 10 ? "c10" :
                                            r.RetryCount >= 5  ? "c5"  :
                                            r.RetryCount >= 2  ? "c2"  : "c1";

                        // Jointure GeoIP depuis les IP bloquées
                        blockedDict.TryGetValue(r.Ip, out var info);
                        string sev     = info?.Severity ?? "-";
                        string country = FormatCountry(info?.Country, info?.CountryCode);
                        string isp     = string.IsNullOrWhiteSpace(info?.Isp) ? "-" : info.Isp!;
                        string org     = string.IsNullOrWhiteSpace(info?.Org) ? "-" : info.Org!;           
                        string rDns    = string.IsNullOrWhiteSpace(info?.ReverseDns) ? "-" : info.ReverseDns!;                     

                        string sevClass    = SeverityToCssClass(sev);
                        string badgeText   = sev;
                        
                        var originEnum = info?.Origin ?? IpOrigin.Unknown;
                        string originClass = "origin-" + OriginToCssClass(originEnum.ToString());
                        string originText  = OriginToDisplay(originEnum.ToString());

                        blockedRetriesRows.Append($@"<tr class='selectable' onclick=""rowClick(this, 'retry-sel')"" data-isp='{WebUtility.HtmlEncode(isp)}' data-org='{WebUtility.HtmlEncode(org)}' data-rdns='{WebUtility.HtmlEncode(rDns)}'>
                            {BuildTrafficCell(info?.IsOutbound ?? false)}
                            <td style='width:30px;text-align:center'><input type='radio' name='retry-sel' value='{ipEnc}'></td>
                            <td class='count-cell'><span class='count-badge blue {countClass}' title='{r.RetryCount} tentatives'>{r.RetryCount}</span></td>
                            <td><b>{ipEnc}</b></td>
                            <td>{WebUtility.HtmlEncode(country)}</td>
                            <td>{WebUtility.HtmlEncode(isp)}</td>
                            <td>{WebUtility.HtmlEncode(org)}</td>
                            <td title='{WebUtility.HtmlEncode(info?.ReverseDns ?? "")}'>{WebUtility.HtmlEncode(Truncate(rDns, 40))}</td>
                            {BuildPastillesCell(engine.GetIpsumLevel(r.Ip), engine.VoiesDe(r.Ip), sev)}
                            <td class='info-cell'>{BuildIpInfoLink(r.Ip, lookupUrl)}</td>
                            <td class='text-center'><span class='badge {sevClass}'>{WebUtility.HtmlEncode(badgeText)}</span></td>
                            <td class='text-center'><span class='badge {originClass}'>{WebUtility.HtmlEncode(originText)}</span></td>
                            <td>{WebUtility.HtmlEncode(r.OriginalDetector ?? "-")}</td>
                            <td data-sort='{r.BlockedAt.ToLocalTime():yyyyMMddHHmmss}'>{r.BlockedAt.ToLocalTime():dd/MM HH:mm:ss}</td>
                            <td data-sort='{r.FirstRetryAt.ToLocalTime():yyyyMMddHHmmss}'>{r.FirstRetryAt.ToLocalTime():dd/MM HH:mm:ss}</td>
                            <td data-sort='{r.LastRetryAt.ToLocalTime():yyyyMMddHHmmss}'>{r.LastRetryAt.ToLocalTime():dd/MM HH:mm:ss}</td>
                        </tr>");
                    }
                }
                else
                {
                    blockedRetriesRows.Append("<tr><td colspan='18' style='text-align:center;color:#888;padding:20px'>" + "Aucune tentative détectée sur les IP bloquées</td></tr>");
                }

                // --- Modèle ---
                var model = new Dictionary<string, object?>
                {
                    ["MachineName"]         = Environment.MachineName,
                    ["LastUpdate"]          = engine.LastUpdateTime == DateTime.MinValue ? "Jamais" : engine.LastUpdateTime.ToString("dd/MM/yyyy HH:mm:ss"),
                    ["ActiveRows"]          = activeRows.ToString(),
                    ["BlockedRows"]         = blockedRows.ToString(),
                    ["HistoryRows"]         = historyRows.ToString(),
                    ["AuditCount"]          = audit.Count,
                    ["AuditRows"]           = auditRows.ToString(),
                    ["ActiveCount"]         = active.Count,
                    ["BlockedCount"]        = blocked.Count,
                    ["PendingRows"]         = pendingRows.ToString(),
                    ["PendingCount"]        = pending.Count,
                    ["BlockedRetriesRows"]  = blockedRetriesRows.ToString(),
                    ["BlockedRetriesCount"] = blockedRetries.Count,
                    ["WinDivertDot"]        = BuildEtatWinDivertDot(engine),
                    ["GeoIpDot"]            = BuildEtatGeoIpDot(engine)
                };

                string html = ViewRenderer.Render("NetPage.html", model);
                html = html.Replace("<!--PEERBAR-->", PeerStatusService.BuildPeerBarHtml(publicHost, https));

                return html;
            }
            catch (Exception ex)
            {
                CoreLog.Write("WebHandler ERROR : " + ex.Message);
                return $"<html><body><h2>Erreur : {WebUtility.HtmlEncode(ex.Message)}</h2></body></html>";
            }
        }

        /// <summary>
        /// Retourne le badge "i" cliquable qui ouvre la fiche AbuseIPDB de l'IP.
        /// Pure ASCII ("i" + CSS) pour éviter tout problème d'encodage.
        /// </summary>
        /// <summary>
        /// Une pastille d'état de la barre « info » de la page web (WinDivert, GeoIP),
        /// avec une infobulle traduite — mêmes couleurs que la barre d'état WPF.
        /// </summary>
        private static string DotEtat(string classe, string infobulle)
            => $"<span class='dot {classe}' title='{WebUtility.HtmlEncode(infobulle)}'></span>";

        /// <summary>Pastille du pilote de capture : verte active, orange en conflit
        /// avec un anti-cheat, grise désactivée (ou état inconnu).</summary>
        private static string BuildEtatWinDivertDot(NetMonitorEngine engine)
        {
            switch (engine.WinDivertStatus)
            {
                case "actif":
                    return DotEtat("dot-green", LanguageManager.Get("Capture par pilote active") ?? "Capture par pilote active");

                case "conflit":
                    return DotEtat("dot-orange",
                        (LanguageManager.Get("Capture suspendue — conflit avec") ?? "Capture suspendue — conflit avec")
                        + " " + engine.ConflitProcessus);

                case "desactive":
                    return DotEtat("dot-gris", LanguageManager.Get("Pilote de capture désactivé") ?? "Pilote de capture désactivé");

                default:
                    return DotEtat("dot-gris", LanguageManager.Get("État du pilote de capture") ?? "État du pilote de capture");
            }
        }

        /// <summary>Pastille de la géolocalisation : verte quand les résolutions passent,
        /// rouge quand le quota de l'API est épuisé, grise désactivée.</summary>
        private static string BuildEtatGeoIpDot(NetMonitorEngine engine)
        {
            var (actif, quotaEpuise, reprise, enCache) = engine.GetGeoIpStatus();

            if (!actif)
                return DotEtat("dot-gris", LanguageManager.Get("Géolocalisation désactivée") ?? "Géolocalisation désactivée");

            if (quotaEpuise)
                return DotEtat("dot-red",
                    (LanguageManager.Get("Quota épuisé — reprise") ?? "Quota épuisé — reprise")
                    + $" {reprise.ToLocalTime():dd/MM HH:mm} — "
                    + string.Format(LanguageManager.Get("{0} IP en cache") ?? "{0} IP en cache", enCache));

            return DotEtat("dot-green",
                string.Format(LanguageManager.Get("Résolutions actives — {0} IP en cache")
                              ?? "Résolutions actives — {0} IP en cache", enCache));
        }

        /// <summary>
        /// Trois cellules de pastilles (IPsum, WinDivert, ETW), juste avant la colonne
        /// Info : mêmes tons que les logos de la fiche. IPsum selon le niveau de
        /// l'adresse (rouge ≥ 7, orange 5-6, vert sinon) ; la voie de capture n'a de
        /// pastille que dans sa colonne, teintée par la sévérité de l'alerte
        /// (Critical/High → rouge, Warning/Info/ToCheck → orange, sinon vert).
        /// niveauIpsum &lt; 0 : pas d'adresse (processus) → cellules vides.
        /// </summary>
        private static string BuildPastillesCell(int niveauIpsum, List<string>? voies, string? severite)
        {
            if (niveauIpsum < 0)
                return "<td class='dot-cell'></td><td class='dot-cell'></td><td class='dot-cell'></td>";

            string tonIpsum = niveauIpsum >= 7 ? "dot-red"
                            : niveauIpsum >= 5 ? "dot-orange"
                            : "dot-green";

            string tonVoie = (severite == "Critical" || severite == "High") ? "dot-red"
                           : (severite == "Warning" || severite == "Info" || severite == "ToCheck") ? "dot-orange"
                           : "dot-green";

            bool aWindivert = voies != null && voies.Any(v => string.Equals(v, "WinDivert", StringComparison.OrdinalIgnoreCase));
            bool aEtw      = voies != null && voies.Any(v => string.Equals(v, "ETW", StringComparison.OrdinalIgnoreCase));

            string titreIpsum = niveauIpsum > 0
                ? $"IPsum : niveau {niveauIpsum} / 10"
                : "IPsum : absente des listes";

            string tdIpsum = $"<td class='dot-cell'><span class='dot {tonIpsum}' title='{WebUtility.HtmlEncode(titreIpsum)}'></span></td>";
            string tdW = aWindivert
                ? $"<td class='dot-cell'><span class='dot {tonVoie}' title='WinDivert'></span></td>"
                : "<td class='dot-cell'><span class='dot dot-vide' title='WinDivert : jamais vue'></span></td>";
            string tdE = aEtw
                ? $"<td class='dot-cell'><span class='dot {tonVoie}' title='ETW'></span></td>"
                : "<td class='dot-cell'><span class='dot dot-vide' title='ETW : jamais vue'></span></td>";

            return tdIpsum + tdW + tdE;
        }

        private static string BuildIpInfoLink(string? ip, string lookupUrlTemplate)
        {
            if (string.IsNullOrWhiteSpace(ip)) return "";

            string url = lookupUrlTemplate.Replace("{ip}", Uri.EscapeDataString(ip));
            string urlEnc  = WebUtility.HtmlEncode(url);
            string ipEnc   = WebUtility.HtmlEncode(ip);

            // Deux icônes vectorielles, tracées en SVG : le « i » ouvre AbuseIPDB,
            // le « + » ouvre la fiche complète servie par /ip-details. Le tracé suit
            // currentColor — la couleur du lien gère le survol, rien à dupliquer.
            const string cercle = "<circle cx='8' cy='8' r='6.4' fill='none' stroke='currentColor' stroke-width='1.5'/>";

            string iconeInfo =
                "<svg viewBox='0 0 16 16' width='18' height='18' aria-hidden='true'>" + cercle +
                "<circle cx='8' cy='4.7' r='1.25' fill='currentColor'/>" +
                "<path d='M8,7.2 V11.8' stroke='currentColor' stroke-width='1.9' stroke-linecap='round'/></svg>";

            string iconePlus =
                "<svg viewBox='0 0 16 16' width='18' height='18' aria-hidden='true'>" + cercle +
                "<path d='M8,4.5 V11.5 M4.5,8 H11.5' stroke='currentColor' stroke-width='1.9' stroke-linecap='round'/></svg>";

            return $"<a href='{urlEnc}' target='_blank' rel='noopener noreferrer' " +
                   $"class='ip-info' title='Voir les informations sur cette IP (AbuseIPDB)'>{iconeInfo}</a>" +
                   $"<a href='#' class='ip-details' data-ip='{ipEnc}' " +
                   $"title='Tout ce que NetMonitor sait de cette adresse' " +
                   $"onclick='return voirDetailsIp(this)'>{iconePlus}</a>";
        }

        /// <summary>
        /// Retourne le badge "i" cliquable qui ouvre la recherche du processus.
        /// L'URL par défaut est Google ; si tu as une propriété settings.ProcessLookupUrl,
        /// remplace la valeur par défaut ci-dessous.
        /// </summary>
        private static string BuildProcessInfoLink(
            string? processName,
            string lookupUrlTemplate = "https://www.google.com/search?q={name}")
        {
            if (string.IsNullOrWhiteSpace(processName)) return "";

            string url = lookupUrlTemplate.Replace("{name}", Uri.EscapeDataString(processName));
            string urlEnc = WebUtility.HtmlEncode(url);

            return $"<a href='{urlEnc}' target='_blank' rel='noopener noreferrer' " +
                   $"class='ip-info' title='Rechercher ce processus sur le web'>i</a>";
        }

        // ============================================================
        //  Page Statistiques
        // ============================================================
        public static async System.Threading.Tasks.Task<string> BuildStatsPageAsync(
            NetMonitorEngine engine,
            NetMonitorSettings settings,
            string publicHost = "localhost",
            bool https = false)
        {
            try
            {
                var stats = await engine.GetStatsAsync();

                string worstClass = stats.WorstSeverity == "critical" ? "danger"
                                  : stats.WorstSeverity == "warning" ? "warning" : "ok";

                var model = new Dictionary<string, object?>
                {
                    ["MachineName"]             = Environment.MachineName,
                    ["GeneratedAt"]             = stats.GeneratedAt.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss"),
                    ["TotalAlerts"]             = stats.TotalAlerts,
                    ["DistinctIps"]             = stats.DistinctIps,
                    ["DistinctCountries"]       = stats.DistinctCountries,
                    ["WorstSeverity"]           = stats.WorstSeverity,
                    ["WorstClass"]              = worstClass,

                    ["ActiveTotal"]             = stats.Active.TotalAlerts,
                    ["ActiveIps"]               = stats.Active.DistinctIps,
                    ["ActiveCountries"]         = stats.Active.DistinctCountries,
                    ["ActiveIpRows"]            = BuildActiveIpRows(stats.Active.TopIps),
                    ["ActiveIspRows"]           = BuildIspRows(stats.Active.TopIsps),
                    ["ActiveCountryRows"]       = BuildCountryRows(stats.Active.TopCountries),
                    ["ActiveDetectorRows"]      = BuildDetectorRows(stats.Active.TopDetectors),
                    ["ActiveMapData"]           = System.Text.Json.JsonSerializer.Serialize(stats.Active.AlertsByCountryCode),
                    
                    ["ActiveSectionTitle"]      = stats.AutoBlockMode ? "IPs bloquées (24h)" : "En attente de traitement",
                    ["ActiveCounts"]            = stats.AutoBlockMode
                        ? $"{stats.Active.DistinctIps} IPs · {stats.Active.DistinctCountries} pays"
                        : $"{stats.Active.TotalAlerts} alertes · {stats.Active.DistinctIps} IPs · {stats.Active.DistinctCountries} pays",
                    ["ActiveTotalLabel"]        = stats.AutoBlockMode ? "IPs bloquées 24h" : "Alertes actives",
                    ["ActiveIpsLabel"]          = stats.AutoBlockMode ? "IPs distinctes"   : "IPs actives",
                    ["ActiveCountriesLabel"]    = stats.AutoBlockMode ? "Pays distincts"   : "Pays actives",
                    ["ActiveWorstLabel"]        = "Pire sévérité",
                    ["ActiveTopIspsTitle"]      = stats.AutoBlockMode ? "Top FAI par pays (24h)" : "Top FAI par pays",
                    ["ActiveIspsCountLabel"]    = stats.AutoBlockMode ? "IPs bloquées" : "Alertes",
                    ["BlockedIspsTitle"]        = "Top FAI par pays (depuis le début)",
                    ["ActiveCountriesTitle"]    = stats.AutoBlockMode ? "Répartition par pays (24h)"      : "Répartition par pays (actives)",
                    ["ActiveDetectorsTitle"]    = stats.AutoBlockMode ? "Répartition par détecteur (24h)" : "Répartition par détecteur (actives)",
                    ["ActiveMapTitle"]          = stats.AutoBlockMode ? "Carte des IPs bloquées (24h)"    : "Carte des IPs actives",                   

                    ["BlockedTotal"]            = stats.Blocked.TotalAlerts,
                    ["BlockedIps"]              = stats.Blocked.DistinctIps,
                    ["BlockedCountries"]        = stats.Blocked.DistinctCountries,
                    ["BlockedIpRows"]           = BuildBlockedIpRows(stats.Blocked.TopIps),
                    ["BlockedIspRows"]          = BuildIspRows(stats.Blocked.TopIsps),
                    ["BlockedCountryRows"]      = BuildCountryRows(stats.Blocked.TopCountries),
                    ["BlockedDetectorRows"]     = BuildDetectorRows(stats.Blocked.TopDetectors),
                    ["BlockedMapData"]          = System.Text.Json.JsonSerializer.Serialize(stats.Blocked.AlertsByCountryCode),
                    
                    // --- Analyses (graphiques) ---
                    ["TopLocalPortsJson"]        = System.Text.Json.JsonSerializer.Serialize(stats.TopLocalPorts),
                    ["TopRemotePortsJson"]       = System.Text.Json.JsonSerializer.Serialize(stats.TopRemotePorts),
                    ["ActivityByHourJson"]       = System.Text.Json.JsonSerializer.Serialize(stats.ActivityByHour),
                    ["ActivityByDayJson"]        = System.Text.Json.JsonSerializer.Serialize(stats.ActivityByDay),
                    ["TopProcessesJson"]         = System.Text.Json.JsonSerializer.Serialize(stats.TopProcesses),
                    ["TopDetectorsJson"]         = System.Text.Json.JsonSerializer.Serialize(stats.TopDetectors),
                    ["SeverityDistributionJson"] = System.Text.Json.JsonSerializer.Serialize(stats.SeverityDistribution),

                    // --- Agressivité par organisation ---
                    ["TopAggressifsJson"] = System.Text.Json.JsonSerializer.Serialize(
                        stats.TopAggressifs,
                        new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase }),

                    // --- Top FAI des IP « toutes en rouge » ---
                    ["TopIspsRougesJson"] = System.Text.Json.JsonSerializer.Serialize(
                        stats.TopIspsRouges,
                        new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase }),
                    
                    // --- Granularités temporelles ---
                    ["ActivityByGranularityJson"] = System.Text.Json.JsonSerializer.Serialize(
                        stats.ActivityByGranularity.ToDictionary(
                            kvp => kvp.Key.ToString(), // Force "Hour", "Day", etc.
                            kvp => kvp.Value
                        ),
                        new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase }
                    ),                   
                };

                string html = ViewRenderer.Render("Stats.html", model);
                html = html.Replace("<!--PEERBAR-->", PeerStatusService.BuildPeerBarHtml(publicHost, https));
                return html;
            }
            catch (Exception ex)
            {
                CoreLog.Write("WebHandler.BuildStatsPageAsync ERROR : " + ex.Message);
                return $"<html><body><h2>Erreur : {WebUtility.HtmlEncode(ex.Message)}</h2></body></html>";
            }
        }

        private static string BuildActiveIpRows(IEnumerable<IpStats> list)
        {
            var sb = new System.Text.StringBuilder();
            foreach (var item in list)
            {
                string sevClass = SeverityToCssClass(item.MaxSeverity);

                string country = string.IsNullOrEmpty(item.CountryCode)
                    ? (item.Country ?? "-")
                    : $"{item.Country} ({item.CountryCode})";

                sb.Append($@"<tr>
                    <td><b>{WebUtility.HtmlEncode(item.Ip)}</b></td>
                    <td>{WebUtility.HtmlEncode(country)}</td>
                    <td><span class='badge {sevClass}'>{item.MaxSeverity}</span></td>
                    <td style='text-align:right'>{item.Count}</td>
                    <td>{item.LastSeen.ToLocalTime():dd/MM HH:mm}</td>
                </tr>");
            }
            if (!list.Any())
                sb.Append("<tr><td colspan='5' style='text-align:center;color:#888;padding:15px'>Aucune donnée</td></tr>");
            return sb.ToString();
        }

        private static string BuildBlockedIpRows(IEnumerable<IpStats> list)
        {
            var sb = new System.Text.StringBuilder();
            foreach (var item in list)
            {
                string country = string.IsNullOrEmpty(item.CountryCode)
                    ? (item.Country ?? "-")
                    : $"{item.Country} ({item.CountryCode})";

                string detector = item.Detectors != null && item.Detectors.Count > 0
                    ? string.Join(", ", item.Detectors)
                    : "-";

                sb.Append($@"<tr>
                    <td><b>{WebUtility.HtmlEncode(item.Ip)}</b></td>
                    <td>{WebUtility.HtmlEncode(country)}</td>
                    <td>{WebUtility.HtmlEncode(item.Isp ?? "-")}</td>
                    <td>{WebUtility.HtmlEncode(detector)}</td>
                    <td>{item.LastSeen.ToLocalTime():dd/MM HH:mm}</td>
                </tr>");
            }
            if (!list.Any())
                sb.Append("<tr><td colspan='5' style='text-align:center;color:#888;padding:15px'>Aucune donnée</td></tr>");
            return sb.ToString();
        }

        private static string BuildIspRows(IEnumerable<IspStats> list, string countLabel = "IPs")
        {
            var sb = new System.Text.StringBuilder();
            foreach (var item in list)
            {
                string country = string.IsNullOrEmpty(item.CountryCode)
                    ? (item.Country ?? "-")
                    : $"{item.Country} ({item.CountryCode})";

                sb.Append($@"<tr>
                    <td><b>{WebUtility.HtmlEncode(item.Isp)}</b></td>
                    <td>{WebUtility.HtmlEncode(country)}</td>
                    <td style='text-align:right'>{item.Count}</td>
                </tr>");
            }
            if (!list.Any())
                sb.Append($"<tr><td colspan='3' style='text-align:center;color:#888;padding:15px'>Aucune donnée</td></tr>");
            return sb.ToString();
        }

        private static string BuildCountryRows(IEnumerable<CountryStats> list)
        {
            var sb = new System.Text.StringBuilder();
            foreach (var c in list)
            {
                string code = string.IsNullOrEmpty(c.CountryCode) ? "" : $" ({c.CountryCode})";
                sb.Append($@"<tr>
                    <td>{WebUtility.HtmlEncode(c.Country)}{code}</td>
                    <td style='text-align:right'>{c.Count}</td>
                    <td style='text-align:right'>{c.DistinctIps}</td>
                </tr>");
            }
            if (!list.Any())
                sb.Append("<tr><td colspan='3' style='text-align:center;color:#888;padding:15px'>Aucune donnée</td></tr>");
            return sb.ToString();
        }

        private static string BuildDetectorRows(IEnumerable<DetectorStats> list)
        {
            var sb = new System.Text.StringBuilder();
            foreach (var d in list)
            {
                sb.Append($@"<tr>
                    <td>{WebUtility.HtmlEncode(d.Detector)}</td>
                    <td style='text-align:right'>{d.Count}</td>
                </tr>");
            }
            if (!list.Any())
                sb.Append("<tr><td colspan='2' style='text-align:center;color:#888;padding:15px'>Aucune donnée</td></tr>");
            return sb.ToString();
        }

        public static async Task<string> BuildMapPageAsync(
            NetMonitorEngine engine,
            NetMonitorSettings settings,
            bool showBlockedOnly = false)
        {
            try
            {
                var stats = await engine.GetStatsAsync();

                var model = new Dictionary<string, object?>
                {
                    ["MachineName"]     = Environment.MachineName,
                    ["MapMode"]         = showBlockedOnly ? "blocked" : "active",
                    ["ActiveMapData"]   = System.Text.Json.JsonSerializer.Serialize(stats.Active.AlertsByCountryCode),
                    ["BlockedMapData"]  = System.Text.Json.JsonSerializer.Serialize(stats.Blocked.AlertsByCountryCode)
                };

                return ViewRenderer.Render("Map.html", model);
            }
            catch (Exception ex)
            {
                CoreLog.Write("WebHandler.BuildMapPageAsync ERROR : " + ex.Message);
                return $"<html><body><h2 style='color:#FF6347;font-family:sans-serif'>Erreur : {WebUtility.HtmlEncode(ex.Message)}</h2></body></html>";
            }
        }
        
        public static async System.Threading.Tasks.Task<string> BuildChartsPageAsync(
            NetMonitorEngine engine,
            NetMonitorSettings settings)
        {
            try
            {
                var stats = await engine.GetStatsAsync();

                var model = new Dictionary<string, object?>
                {
                    ["TopLocalPortsJson"]        = System.Text.Json.JsonSerializer.Serialize(stats.TopLocalPorts),
                    ["TopRemotePortsJson"]       = System.Text.Json.JsonSerializer.Serialize(stats.TopRemotePorts),
                    ["ActivityByHourJson"]       = System.Text.Json.JsonSerializer.Serialize(stats.ActivityByHour),
                    ["ActivityByDayJson"]        = System.Text.Json.JsonSerializer.Serialize(stats.ActivityByDay),
                    ["TopDetectorsJson"]         = System.Text.Json.JsonSerializer.Serialize(stats.TopDetectors),
                    ["SeverityDistributionJson"] = System.Text.Json.JsonSerializer.Serialize(stats.SeverityDistribution)
                };

                return ViewRenderer.Render("Charts.html", model);
            }
            catch (Exception ex)
            {
                CoreLog.Write("WebHandler.BuildChartsPageAsync ERROR : " + ex.Message);
                return $"<html><body><h2 style='color:#FF6347;font-family:sans-serif'>Erreur : {WebUtility.HtmlEncode(ex.Message)}</h2></body></html>";
            }
        }

        public static string BuildWhitelistPage(NetMonitorEngine engine, NetMonitorSettings settings, string publicHost = "localhost", bool https = false)
        {
            try
            {
                var entries = engine.GetWhitelistEntries()
                    .OrderBy(e => e.Name)
                    .ThenBy(e => e.Path)
                    .ToList();

                var rows = new System.Text.StringBuilder();
                if (entries.Count > 0)
                {
                    foreach (var e in entries)
                    {
                        string pathEnc = WebUtility.HtmlEncode(e.Path);
                        string nameEnc = WebUtility.HtmlEncode(e.Name);
                        // Une entrée autorisée par chemin n a pas d éditeur : on le dit,
                        // sinon la colonne afficherait un tiret sans explication.
                        string publisherEnc = WebUtility.HtmlEncode(
                            e.ConfianceParChemin
                                ? "Autorisé par chemin"
                                : (string.IsNullOrWhiteSpace(e.Publisher) ? "-" : e.Publisher));
                        string shaDisplay = string.IsNullOrWhiteSpace(e.Sha256)
                            ? "-"
                            : (e.Sha256.Length > 12 ? e.Sha256.Substring(0, 12) + "…" : e.Sha256);
                        string shaEnc = WebUtility.HtmlEncode(shaDisplay);
                        string shaTitle = WebUtility.HtmlEncode(e.Sha256 ?? "");
                        string enabledAttr = e.Enabled ? "checked" : "";

                        rows.Append($@"<tr>
                            <td>{nameEnc}</td>
                            <td title='{pathEnc}'>{WebUtility.HtmlEncode(Truncate(e.Path, 60))}</td>
                            <td style='text-align:center'>
                                <input type='checkbox' {enabledAttr}
                                       onchange=""toggleWhitelist(this, '{WebUtility.HtmlEncode(e.Path.Replace("'", "\\'"))}')"">
                            </td>
                            <td title='{publisherEnc}'>{publisherEnc}</td>
                            <td title='{shaTitle}' style='font-family:Consolas,monospace;font-size:11px'>{shaEnc}</td>
                            <td style='text-align:center'>
                                <button type='button' class='action-btn danger' style='padding:2px 8px'
                                        onclick=""removeWhitelist('{WebUtility.HtmlEncode(e.Path.Replace("'", "\\'"))}')"">🗑</button>
                            </td>
                        </tr>");
                    }
                }
                else
                {
                    rows.Append("<tr><td colspan='6' style='text-align:center;color:#888;padding:20px'>Aucune entrée dans la liste blanche</td></tr>");
                }

                var model = new Dictionary<string, object?>
                {
                    ["MachineName"]  = Environment.MachineName,
                    ["LastUpdate"]   = engine.LastUpdateTime == DateTime.MinValue ? "Jamais" : engine.LastUpdateTime.ToString("dd/MM/yyyy HH:mm:ss"),
                    ["WhitelistRows"] = rows.ToString(),
                    ["WhitelistCount"] = entries.Count,
                    ["ActiveCount"]   = entries.Count(e => e.Enabled)
                };

                string html = ViewRenderer.Render("WhitelistPage.html", model);
                html = html.Replace("<!--PEERBAR-->", PeerStatusService.BuildPeerBarHtml(publicHost, https));
                return html;
            }
            catch (Exception ex)
            {
                CoreLog.Write("WebHandler.BuildWhitelistPage ERROR : " + ex.Message);
                return $"<html><body><h2>Erreur : {WebUtility.HtmlEncode(ex.Message)}</h2></body></html>";
            }
        }

        private static string Truncate(string? text, int max)
        {
            if (string.IsNullOrEmpty(text)) return "-";
            return text.Length <= max ? text : text.Substring(0, max - 1) + "…";
        }

        private static string FormatCountry(string? country, string? code)
        {
            if (string.IsNullOrWhiteSpace(country)) return "-";
            if (string.IsNullOrWhiteSpace(code))   return country;
            return $"{country} ({code})";
        }
        
        /// <summary>
        /// Mappe une sévérité (enum stringifiée) vers sa classe CSS.
        /// Accepte les 5 nouveaux niveaux + les valeurs legacy (High, Info, "-").
        /// </summary>
        private static string SeverityToCssClass(string? severity) => severity switch
        {
            "Whitelist"   => "whitelist",
            "Whitelisted" => "whitelist",
            "Safe"        => "safe",
            "Bot"         => "bot",
            "Crawler"     => "crawler",
            "Trusted"     => "trusted",
            "ToCheck"     => "tocheck",
            "Warning"     => "warning",
            "Info"        => "warning",
            "High"        => "critical",
            "Critical"    => "critical",
            _             => "unknown"
        };

        /// <summary>
        /// Mappe une origine (enum stringifiée) vers sa classe CSS.
        /// </summary>
        private static string OriginToCssClass(string? origin) => origin switch
        {
            "Scanner"    => "scanner",     // violet
            "Crawler"    => "crawler",     // bleu foncé
            "Bot"        => "bot",         // bleu clair
            "Microsoft"  => "microsoft",   // bleu MS
            "Blacklist"  => "blacklist",   // rouge sombre
            "Whitelist"  => "whitelist",   // blanc
            "Cloudflare" => "cloudflare",  // orange
            "Local"      => "local",       // gris bleuté
            _            => "unknown"      // gris
        };

        /// <summary>
        /// Mappe une origine vers son libellé d'affichage.
        /// </summary>
        private static string OriginToDisplay(string? origin) => origin switch
        {
            "Scanner"    => "Scanner",
            "Crawler"    => "Crawler",
            "Bot"        => "Bot",
            "Microsoft"  => "Microsoft",
            "Blacklist"  => "Blacklist",
            "Whitelist"  => "Whitelist",
            "Cloudflare" => "Cloudflare",
            "Local"      => "Local",
            // Origine non déterminée : on le dit, au lieu de laisser un tiret qui
            // se confond avec une cellule vide.
            _            => LanguageManager.Get("Inconnu") ?? "Inconnu"
        };
        
        /// <summary>
        /// Retourne une cellule &lt;td&gt; avec une flèche ▲ (sortant) ou ▼ (entrant).
        /// </summary>
        private static string BuildTrafficCell(bool isOutbound)
        {
            string icon  = isOutbound ? "▲" : "▼";
            string css   = isOutbound ? "traffic-out" : "traffic-in";
            string title = isOutbound ? "Trafic sortant" : "Trafic entrant";
            return $"<td class='traffic-cell {css}' title='{title}'>{icon}</td>";
        }                             
    }
}