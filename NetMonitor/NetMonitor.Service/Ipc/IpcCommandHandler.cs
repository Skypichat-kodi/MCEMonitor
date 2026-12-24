using System;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Text.Json;
using NetMonitor.Service.Web;
using NetMonitor.Service.Models;

namespace NetMonitor.Service.Ipc
{
    public class IpcCommandHandler
    {
        private readonly NetMonitorEngine _engine;
        private readonly NetMonitorSettings _settings;

        public IpcCommandHandler(NetMonitorEngine engine, NetMonitorSettings settings)
        {
            _engine = engine;
            _settings = settings;
        }

        public void Handle(string command, NamedPipeServerStream server)
        {
        
            // ═══════════════════════════════════════════════════════════
            //  Commandes avec argument (doivent être en StartsWith)
            // ═══════════════════════════════════════════════════════════
            if (command.StartsWith("revoke-trusted-device ", StringComparison.OrdinalIgnoreCase))
            {
                HandleRevokeTrustedDevice(server, command);
                return;
            }

            if (command.StartsWith("revoke-trusted-devices", StringComparison.OrdinalIgnoreCase))
            {
                HandleRevokeTrustedDevices(server);
                return;
            }

            // Export PDF restreint à certaines sections : « export-pdf blocked,audit ».
            if (command.StartsWith("export-pdf ", StringComparison.OrdinalIgnoreCase))
            {
                HandleExportPdf(server, command.Substring("export-pdf ".Length));
                return;
            }
                    
            // ═══════════════════════════════════════════════════════════
            //  Commandes *-b64 (payload JSON encodé en base64)
            //  Résout les injections via | et & dans les valeurs libres
            //  (messages, mots de passe, patterns…).
            //  ⚠ Doivent être testées AVANT les commandes legacy.
            // ═══════════════════════════════════════════════════════════
            if (command.StartsWith("block-ip-b64 ", StringComparison.OrdinalIgnoreCase))
            {
                HandleBlockIpB64(command, server);
                return;
            }

            if (command.StartsWith("set-web-config-b64 ", StringComparison.OrdinalIgnoreCase))
            {
                HandleSetWebConfigB64(command, server);
                return;
            }

            if (command.StartsWith("add-pattern-b64 ", StringComparison.OrdinalIgnoreCase))
            {
                HandleAddPatternB64(command, server);
                return;
            }

            if (command.StartsWith("set-manual-severity-b64 ", StringComparison.OrdinalIgnoreCase))
            {
                HandleSetManualSeverityB64(command, server);
                return;
            }

            if (command.StartsWith("set-blocked-ip-origin-b64 ", StringComparison.OrdinalIgnoreCase))
            {
                HandleSetBlockedIpOriginB64(command, server);
                return;
            }

            if (command.StartsWith("set-history-origin-b64 ", StringComparison.OrdinalIgnoreCase))
            {
                HandleSetHistoryOriginB64(command, server);
                return;
            }

            if (command.StartsWith("toggle-whitelist-entry-b64 ", StringComparison.OrdinalIgnoreCase))
            {
                HandleToggleWhitelistEntryB64(command, server);
                return;
            }

            if (command.StartsWith("set-web-config ", StringComparison.OrdinalIgnoreCase))
            {
                HandleSetWebConfig(command, server);
                return;
            }

            if (command.StartsWith("block-ip ", StringComparison.OrdinalIgnoreCase))
            {
                HandleBlockIp(command, server);
                return;
            }

            if (command.StartsWith("unblock-ip ", StringComparison.OrdinalIgnoreCase))
            {
                HandleUnblockIp(command, server);
                return;
            }

            if (command.StartsWith("net.unblockip ", StringComparison.OrdinalIgnoreCase))
            {
                string ip = command.Substring("net.unblockip ".Length).Trim();
                if (string.IsNullOrWhiteSpace(ip))
                {
                    IpcResponse.Error(server, "IP manquante");
                }
                else
                {
                    // Utilise le moteur pour retirer l'IP de la liste interne
                    // ET resynchroniser les règles pare-feu (blocks groupés)
                    bool ok = _engine.UnblockIp(ip);
                    IpcResponse.Json(server, new { status = ok ? "ok" : "error", unblocked = ok, ip });
                }
                return;
            }
            
            if (command.StartsWith("whitelist-process ", StringComparison.OrdinalIgnoreCase))
            {
                string path = command.Substring("whitelist-process ".Length).Trim();
                bool ok = _engine.WhitelistProcess(path);
                IpcResponse.Json(server, new { status = ok ? "ok" : "error", whitelisted = ok, path });
                return;
            }

            if (command.StartsWith("allow-process-path ", StringComparison.OrdinalIgnoreCase))
            {
                string path = command.Substring("allow-process-path ".Length).Trim();
                bool ok = _engine.AutoriserProcessusParChemin(path);
                IpcResponse.Json(server, new { status = ok ? "ok" : "error", whitelisted = ok, path });
                return;
            }

            if (command.StartsWith("block-process ", StringComparison.OrdinalIgnoreCase))
            {
                string path = command.Substring("block-process ".Length).Trim();
                bool ok = _engine.BlockProcess(path, out string err);
                IpcResponse.Json(server, new { status = ok ? "ok" : "error", blocked = ok, path, message = err });
                return;
            }

            if (command.StartsWith("unblock-process ", StringComparison.OrdinalIgnoreCase))
            {
                string path = command.Substring("unblock-process ".Length).Trim();
                bool ok = _engine.UnblockProcess(path);
                IpcResponse.Json(server, new { status = ok ? "ok" : "error", unblocked = ok, path });
                return;
            }

            if (command.StartsWith("unwhitelist-process ", StringComparison.OrdinalIgnoreCase))
            {
                string path = command.Substring("unwhitelist-process ".Length).Trim();
                bool ok = _engine.RemoveWhitelistEntry(path);
                IpcResponse.Json(server, new { status = ok ? "ok" : "error", unwhitelisted = ok, path });
                return;
            }

            if (command.StartsWith("toggle-whitelist-entry ", StringComparison.OrdinalIgnoreCase))
            {
                string payload = command.Substring("toggle-whitelist-entry ".Length).Trim();
                int sep = payload.LastIndexOf('|');
                if (sep <= 0)
                {
                    IpcResponse.Error(server, "format invalide");
                    return;
                }
                string path = payload.Substring(0, sep);
                string enabledStr = payload.Substring(sep + 1).Trim();
                bool enabled = enabledStr.Equals("true", StringComparison.OrdinalIgnoreCase);

                bool ok = _engine.SetWhitelistEntryEnabled(path, enabled);
                IpcResponse.Json(server, new { status = ok ? "ok" : "error", toggled = ok, path, enabled });
                return;
            }
            
            if (command.StartsWith("dismiss-pending ", StringComparison.OrdinalIgnoreCase))
            {
                // On prend tout ce qui suit la commande, car un chemin peut contenir des espaces
                string path = command.Substring("dismiss-pending ".Length).Trim();
                
                if (string.IsNullOrWhiteSpace(path))
                {
                    IpcResponse.Error(server, "Chemin manquant");
                    return;
                }

                bool ok = _engine.DismissPendingProcess(path);
                IpcResponse.Json(server, new { status = ok ? "ok" : "error", dismissed = ok, path });
                return;
            }            

            if (command.StartsWith("set-manual-severity ", StringComparison.OrdinalIgnoreCase))
            {
                HandleSetManualSeverity(server, command);
                return;
            }

            if (command.StartsWith("mark-safe ", StringComparison.OrdinalIgnoreCase))
            {
                string ip = command.Substring("mark-safe ".Length).Trim();
                bool ok = _engine.MarkSafe(ip);
                IpcResponse.Json(server, new { status = ok ? "ok" : "error", ip, marked = ok });
                return;
            }
 
            if (command.StartsWith("add-pattern ", StringComparison.OrdinalIgnoreCase))
            {
                HandleAddPattern(command, server);
                return;
            } 
                              
            switch (command.ToLowerInvariant())
            {
                case "get-status":                  HandleGetStatus(server); break;
                case "get-problems":                HandleGetProblems(server); break;
                case "get-alerts":                  HandleGetAlerts(server); break;
                case "get-connections":             HandleGetConnections(server); break;
                case "get-config":                  HandleGetConfig(server); break;
                case "clear-alerts":                HandleClearAlerts(server); break;
                case "reload-config":               HandleReloadConfig(server); break;
                case "force-scan":                  HandleForceScan(server); break;
                case "shutdown":                    HandleShutdown(server); break;
                case "get-web-status":              HandleGetWebStatus(server); break;
                case "get-geoip-status":            HandleGetGeoIpStatus(server); break;
                case "get-active":                  HandleGetActiveIntrusions(server); break;
                case "clear-active":                HandleClearActiveIntrusions(server); break;
                case string s when s.StartsWith("ignore-ip "): HandleIgnoreIp(s, server); break;
                case string s when s.StartsWith("get-ip-details "): HandleGetIpDetails(s, server); break;
                case string s when s.StartsWith("export-fiche-ip "): HandleExportFicheIp(s, server); break;
                case "get-blocked":                 HandleGetBlockedIps(server); break;
                case "get-audit":                   HandleGetAudit(server); break;
                case "clear-audit":                 HandleClearAudit(server); break;
                case "export-pdf":                  HandleExportPdf(server); break;
                case "get-stats":                   HandleGetStats(server); break;
                case "get-pending-processes":       HandleGetPendingProcesses(server); break;
                case "get-blocked-retries":         HandleGetBlockedIpRetries(server); break;
                case "clear-blocked-retries":       HandleClearBlockedIpRetries(server); break;
                case "get-whitelist":               HandleGetWhitelist(server); break;
                case "get-audit-grouped":           HandleGetAuditGrouped(server); break;
                case "get-persistent-problems":     HandleGetPersistentProblems(server); break;
                case "restart-computer":            HandleRestartComputer(server); break;
                case "clear-all-blocked":           HandleClearAllBlocked(server); break;
                case "reevaluate-blocked":          HandleReevaluateBlocked(server); break;
                case "restore-default-patterns":    HandleRestoreDefaultPatterns(server); break;
                case "reset-all":                   HandleResetAll(server); break;
                case "get-trusted-devices":         HandleGetTrustedDevices(server); break;                                                                                                          
                case "firewall-release":            HandleFirewallRelease(server); break;
                default:                            IpcResponse.Error(server, "unknown command"); break;
            }
        }

        /// <summary>
        /// Décode un payload base64 → JSON, et retourne un JsonDocument prêt à l'emploi.
        /// Retourne null en cas d'erreur (base64 invalide ou JSON mal formé).
        /// </summary>
        private static JsonDocument? TryDecodeB64Json(string base64Payload)
        {
            try
            {
                string json = Encoding.UTF8.GetString(Convert.FromBase64String(base64Payload));
                return JsonDocument.Parse(json);
            }
            catch (Exception ex)
            {
                CoreLog.Warn($"[IPC-B64] Décodage échoué : {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// Extrait une string d'un JsonElement (null si absent ou null JSON).
        /// </summary>
        private static string? GetJsonString(JsonElement root, string prop)
        {
            if (!root.TryGetProperty(prop, out var el)) return null;
            if (el.ValueKind == JsonValueKind.Null) return null;
            return el.GetString();
        }

        /// <summary>
        /// Extrait un bool d'un JsonElement (défaut = false si absent).
        /// </summary>
        private static bool GetJsonBool(JsonElement root, string prop)
        {
            if (!root.TryGetProperty(prop, out var el)) return false;
            return el.ValueKind == JsonValueKind.True;
        }

        /// <summary>
        /// Extrait un int d'un JsonElement (0 si absent ou invalide).
        /// </summary>
        private static int GetJsonInt(JsonElement root, string prop)
        {
            if (!root.TryGetProperty(prop, out var el)) return 0;
            return el.TryGetInt32(out var val) ? val : 0;
        }

        /// <summary>
        /// Réanalyse les blocages existants : recalcul de la sévérité et de
        /// l'origine, plus la liste de ceux qui ne seraient plus décidés
        /// aujourd'hui. Aucune IP n'est débloquée ici : l'interface propose.
        /// </summary>
        private void HandleReevaluateBlocked(NamedPipeServerStream server)
        {
            try
            {
                var report = _engine.ReanalyzeBlockedIps();
                IpcResponse.Json(server, report);
            }
            catch (Exception ex)
            {
                CoreLog.Error("Erreur HandleReevaluateBlocked : " + ex.Message);
                IpcResponse.Error(server, ex.Message);
            }
        }

        /// <summary>
        /// Convertit le nom d'origine envoyé par l'interface en enum. Toute valeur
        /// inconnue ou absente donne Unknown, jamais une exception.
        /// </summary>
        private static IpOrigin ParseOrigin(string? value)
            => Enum.TryParse<IpOrigin>(value, ignoreCase: true, out var origin)
                ? origin
                : IpOrigin.Unknown;

        private void HandleClearAllBlocked(NamedPipeServerStream server)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                bool ok = _engine.ClearAllBlockedIps();
                sw.Stop();
                CoreLog.Info($"[CLEAR-ALL] Terminé en {sw.ElapsedMilliseconds} ms");
                IpcResponse.Json(server, new { status = ok ? "ok" : "error", cleared = ok, elapsedMs = sw.ElapsedMilliseconds });
            }
            catch (Exception ex)
            {
                sw.Stop();
                CoreLog.Error($"HandleClearAllBlocked ({sw.ElapsedMilliseconds} ms) : " + ex.Message);
                try { IpcResponse.Error(server, ex.Message); } catch { }
            }
        }
        
        private void HandleGetStatus(NamedPipeServerStream server)
        {
            IpcResponse.Json(server, new
            {
                running = _engine.IsRunning,
                lastUpdate = _engine.LastUpdateTime,
                worstSeverity = _engine.WorstSeverity,
                alertCount = _engine.GetAlerts().Count,
                connectionCount = _engine.GetRecentConnections(1000).Count,
                winDivert = _engine.WinDivertStatus,
                winDivertConflit = _engine.ConflitProcessus ?? ""
            });
        }

        private void HandleGetProblems(NamedPipeServerStream server)
        {
            try
            {
                var problems = _engine.GetProblems(20);
                IpcResponse.Json(server, problems);
            }
            catch (Exception ex)
            {
                IpcResponse.Error(server, ex.Message);
            }
        }

        private void HandleRestoreDefaultPatterns(NamedPipeServerStream server)
        {
            try
            {
                _settings.RestoreDefaultPatterns();
                _engine.ReloadConfig();

                // ⚠ Réévalue toutes les IPs bloquées : les patterns qui les
                // classaient (ex: "Tamatiya EOOD" en Crawler) ont disparu, donc
                // elles doivent revenir à leur sévérité de détecteur (Critical
                // pour Blacklist) au lieu de rester sur l'ancien classement.
                int reevaluated = _engine.ReevaluateAllBlockedIps();

                CoreLog.Info($"IPC : patterns restaurés aux valeurs par défaut ({reevaluated} IP(s) réévaluée(s))");
                IpcResponse.Json(server, new { status = "ok", restored = true, reevaluated });
            }
            catch (Exception ex)
            {
                CoreLog.Error("Erreur HandleRestoreDefaultPatterns : " + ex.Message);
                IpcResponse.Error(server, ex.Message);
            }
        }

        /// <summary>
        /// Réinitialisation complète, déclenchée par le bouton rouge des réglages.
        /// Le moteur libère les IP, vide les historiques et supprime les fichiers
        /// d'état ; les réglages repartent ensuite des valeurs d'usine, le serveur
        /// web restant intact.
        /// </summary>
        private void HandleResetAll(NamedPipeServerStream server)
        {
            try
            {
                var bilan = _engine.ReinitialiserTout();

                // Les réglages repartent des valeurs d'usine. RestaurerDefauts()
                // écrit un fichier neuf puis le relit : supprimer le fichier seul ne
                // changeait rien, Reload() n'appliquant que les clés présentes.
                _settings.RestaurerDefauts();
                _engine.ReloadConfig();

                CoreLog.Info($"[RESET] Terminé : {bilan["ipsLiberees"]} IP(s) libérée(s), " +
                             $"{bilan["fichiersSupprimes"]} fichier(s) supprimé(s), réglages par défaut");

                IpcResponse.Json(server, new
                {
                    status = "ok",
                    ipsLiberees = bilan["ipsLiberees"],
                    fichiersSupprimes = bilan["fichiersSupprimes"]
                });

                // L'interface tourne sans élévation : « schtasks /Run » lui serait
                // refusé, et le service tourne en SYSTEM. Il se relance donc lui-même.
                // Le mutex d'instance unique n'est rendu qu'à la sortie : la relance
                // patiente trois secondes, le temps que ce processus disparaisse.
                Task.Delay(600).ContinueWith(_ =>
                {
                    try
                    {
                        string? exe = Environment.ProcessPath;

                        if (!string.IsNullOrEmpty(exe))
                        {
                            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe",
                                $"/c ping -n 4 127.0.0.1 >nul & start \"\" \"{exe}\"")
                            {
                                CreateNoWindow = true,
                                UseShellExecute = false
                            });

                            CoreLog.Info("[RESET] Relance du service programmée.");
                        }
                    }
                    catch (Exception ex)
                    {
                        CoreLog.Warn("[RESET] Relance impossible : " + ex.Message);
                    }

                    Environment.Exit(0);
                });
            }
            catch (Exception ex)
            {
                CoreLog.Error("Erreur HandleResetAll : " + ex.Message);
                IpcResponse.Error(server, ex.Message);
            }
        }

        private void HandleGetAlerts(NamedPipeServerStream server)        {
            try
            {
                var alerts = _engine.GetAlerts();
                var projected = alerts.Select(a => new
                {
                    timestamp      = a.Timestamp,
                    source         = a.Source,
                    severity       = a.Severity.ToString(),
                    message        = a.Message,
                    remoteIp       = a.RemoteIp,
                    remotePort     = a.RemotePort,
                    localPort      = a.LocalPort,
                    pid            = a.Pid,
                    processName    = a.ProcessName,
                    processPath    = a.ProcessPath,
                    trustReason    = a.TrustReason,
                    details        = a.Details,
                    isKnownScanner = a.IsKnownScanner,
                    country        = a.Country,
                    countryCode    = a.CountryCode,
                    isp            = a.Isp,
                    org            = a.Org,           
                    reverseDns     = a.ReverseDns,                     
                    isOutbound     = a.IsOutbound,           
                    // Sans ce champ, l'historique des intrusions affichait « Inconnu »
                    // sur toutes ses lignes : le DTO côté UI n'avait rien à lire.
                    origin         = a.Origin.ToString(),
                    trustedList    = a.TrustedList,
                    voie           = string.IsNullOrWhiteSpace(a.Voie) ? NetMonitorEngine.VoieDepuisMessage(a.Message) : a.Voie,
                    voies  = _engine.VoiesDe(a.RemoteIp),
                    ipsumNiveau    = _engine.GetIpsumLevel(a.RemoteIp),
                }).ToList();

                IpcResponse.Json(server, projected);
            }
            catch (Exception ex)
            {
                IpcResponse.Error(server, ex.Message);
            }
        }
        
        private void HandleGetConnections(NamedPipeServerStream server)
        {
            try
            {
                var conns = _engine.GetRecentConnections(300);

                var projected = conns.Select(c => new
                {
                    pid = c.Pid,
                    processName = c.ProcessName,
                    localIp = c.LocalIp,
                    localPort = c.LocalPort,
                    remoteIp = c.RemoteIp,
                    remotePort = c.RemotePort,
                    protocol = c.Protocol.ToString(),   // <-- enum ? string explicite
                    timestamp = c.Timestamp
                }).ToList();

                IpcResponse.Json(server, projected);
            }
            catch (Exception ex)
            {
                IpcResponse.Error(server, ex.Message);
            }
        }

        private void HandleGetConfig(NamedPipeServerStream server)
        {
            IpcResponse.Json(server, new
            {
                portScanWindowSeconds    = _settings.PortScanWindowSeconds,
                portScanThreshold        = _settings.PortScanThreshold,
                beaconWindowSeconds      = _settings.BeaconWindowSeconds,
                beaconMinHits            = _settings.BeaconMinHits,
                beaconJitterTolerancePct = _settings.BeaconJitterTolerancePct,
                autoBlock                = _settings.AutoBlock,
                autoBlockCritical        = _settings.AutoBlockCritical,
                autoBlockWarning         = _settings.AutoBlockWarning,
                blockKnownScanners       = _settings.BlockKnownScanners,
                emailDigestEnabled       = _settings.EmailDigestEnabled,
                emailDigestIntervalMinutes = _settings.EmailDigestIntervalMinutes,
                ignoredNetworks          = _settings.IgnoredNetworks,
                disableFilters           = _settings.DisableFilters,
                blacklistLevel           = _settings.BlacklistLevel,
                blacklistLastUpdate      = _settings.BlacklistLastUpdate,

                // Robots d'exploration
                googleIpRangeEnabled            = _settings.GoogleIpRangeEnabled,
                googleIpRangeRefreshHours       = _settings.GoogleIpRangeRefreshHours,
                microsoftIpRangeEnabled         = _settings.MicrosoftIpRangeEnabled,
                microsoftIpRangeRefreshHours    = _settings.MicrosoftIpRangeRefreshHours,
                awsIpRangeEnabled               = _settings.AwsIpRangeEnabled,
                awsIpRangeRefreshHours          = _settings.AwsIpRangeRefreshHours,
                microsoftIpRangeUrl             = _settings.MicrosoftIpRangeUrl,
                googleIpRangeUrlCommon          = _settings.GoogleIpRangeUrlCommon,
                googleIpRangeUrlSpecial         = _settings.GoogleIpRangeUrlSpecial,
                googleIpRangeUrlUser            = _settings.GoogleIpRangeUrlUser,
                awsIpRangeUrl                   = _settings.AwsIpRangeUrl,                
                blockBots                       = _settings.BlockBots,
                blockCrawlers                   = _settings.BlockCrawlers,
                crawlerPatterns                 = _settings.CrawlerPatterns,

                // Pilote de capture
                winDivertEnabled                = _settings.WinDivertEnabled,
                driverConflictProcesses         = _settings.DriverConflictProcesses,

                // Scanners de recherche (Trusted)
                scannerPatterns          = _settings.ScannerPatterns,

                // Patterns de classification (manquants avant → data loss au Save)
                safePatterns             = _settings.SafePatterns,
                criticalPatterns         = _settings.CriticalPatterns,
                whitelistPatterns        = _settings.WhitelistPatterns,

                // Protection des ports (pare-feu)
                portGuardRules           = _settings.PortGuardRules
                    .Select(r => new { port = r.Port, hote = r.Hote }).ToArray(),
            });
        }

        private void HandleClearAlerts(NamedPipeServerStream server)
        {
            try
            {
                _engine.ClearAlerts();
                CoreLog.Write("IPC : historique des alertes vidé");
                IpcResponse.Ok(server);
            }
            catch (Exception ex)
            {
                CoreLog.Write("Erreur HandleClearAlerts : " + ex.Message);
                IpcResponse.Error(server, ex.Message);
            }
        }

        private void HandleReloadConfig(NamedPipeServerStream server)
        {
            try
            {
                _engine.ReloadConfig();
                IpcResponse.Ok(server);
            }
            catch (Exception ex)
            {
                CoreLog.Write("Erreur HandleReloadConfig : " + ex.Message);
                IpcResponse.Error(server, ex.Message);
            }
        }

        private void HandleForceScan(NamedPipeServerStream server)
        {
            try
            {
                _engine.ForceScan();
                IpcResponse.Ok(server);
            }
            catch (Exception ex)
            {
                CoreLog.Write("Erreur HandleForceScan : " + ex.Message);
                IpcResponse.Error(server, ex.Message);
            }
        }

        private void HandleRestartComputer(NamedPipeServerStream server)
        {
            try
            {
                CoreLog.Info("IPC : redémarrage de l'ordinateur demandé par l'UI");

                var psi = new System.Diagnostics.ProcessStartInfo(
                    "shutdown.exe",
                    "/r /t 10 /c \"NetMonitor : redémarrage pour débloquer le pilote WinDivert\"")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden
                };

                System.Diagnostics.Process.Start(psi);

                // On répond OK tout de suite : le shutdown est planifié avec un délai de 10 s.
                IpcResponse.Ok(server);
            }
            catch (Exception ex)
            {
                CoreLog.Error("Erreur HandleRestartComputer : " + ex.Message);
                IpcResponse.Error(server, ex.Message);
            }
        }

        private void HandleShutdown(NamedPipeServerStream server)
        {
            CoreLog.Write("IPC : shutdown demandé");

            // L'arrêt est planifié AVANT de répondre. Le client peut avoir fermé le
            // tube — c'est le cas du Tray, qui écrit puis s'en va —, et une écriture
            // qui lève interromprait le handler : le service ne s'arrêterait jamais
            // proprement, ProcessExit ne passerait pas, et le pilote WinDivert
            // resterait chargé, bloquant les jeux protégés par un anti-cheat.
            System.Threading.Tasks.Task.Delay(500).ContinueWith(_ => Environment.Exit(0));

            try { IpcResponse.Ok(server); }
            catch { /* client déjà parti : l'arrêt est enclenché, c'est l'essentiel */ }
        }

        private void HandleGetWhitelist(NamedPipeServerStream server)
        {
            try
            {
                var list = _engine.GetWhitelistEntries();
                IpcResponse.Json(server, list);
            }
            catch (Exception ex) { IpcResponse.Error(server, ex.Message); }
        }
        
        /// <summary>
        /// Désinstallation (appelé par le désinstalleur) : retire tes règles pare-feu
        /// NetMonitor sans vider les fichiers d'état. Une réinstallation retrouve
        /// alors les IP bloquées et la protection des ports.
        /// </summary>
        private void HandleFirewallRelease(NamedPipeServerStream server)
        {
            try
            {
                _engine.LibererPareFou();
                IpcResponse.Json(server, new { status = "ok", released = true });
            }
            catch (Exception ex)
            {
                CoreLog.Error("Erreur HandleFirewallRelease : " + ex.Message);
                IpcResponse.Error(server, ex.Message);
            }
        }

        /// <summary>État de la géolocalisation, pour l indicateur de la barre d état.</summary>
        private void HandleGetGeoIpStatus(NamedPipeServerStream server)
        {
            try
            {
                var (actif, quotaEpuise, reprise, enCache) = _engine.GetGeoIpStatus();

                IpcResponse.Json(server, new
                {
                    enabled     = actif,
                    quota       = quotaEpuise,
                    resumeAt    = reprise,
                    cached      = enCache
                });
            }
            catch (Exception ex) { IpcResponse.Error(server, ex.Message); }
        }

        private void HandleGetWebStatus(NamedPipeServerStream server)
        {
            IpcResponse.Json(server, new
            {
                enabled = _settings.WebEnabled,
                port = _settings.WebPort,
                username = _settings.WebUsername,
                password = _settings.WebPassword
            });
        }

        private void HandleSetWebConfig(string command, NamedPipeServerStream server)
        {
            try
            {
                string payload = command.Substring("set-web-config ".Length).Trim();
                var parts = payload.Split('&');

                foreach (var part in parts)
                {
                    var kv = part.Split('=', 2);
                    if (kv.Length != 2) continue;

                    string key = kv[0].Trim().ToLower();
                    string val = kv[1].Trim();

                    switch (key)
                    {
                        case "enabled":
                            if (bool.TryParse(val, out bool e)) _settings.WebEnabled = e;
                            break;
                        case "port":
                            if (int.TryParse(val, out int p)) _settings.WebPort = p;
                            break;
                        case "username":
                            _settings.WebUsername = val;
                            break;
                        case "password":
                            _settings.WebPassword = val;
                            break;
                    }
                }

                _settings.SaveWeb();
                Program.RestartWebServer();

                CoreLog.Write($"IPC : config WebServer mise à jour (enabled={_settings.WebEnabled}, port={_settings.WebPort})");
                IpcResponse.Ok(server);
            }
            catch (Exception ex)
            {
                CoreLog.Write("Erreur HandleSetWebConfig : " + ex.Message);
                IpcResponse.Error(server, ex.Message);
            }
        }

        private void HandleGetActiveIntrusions(NamedPipeServerStream server)
        {
            try
            {
                var list = _engine.GetActiveIntrusions();
                var projected = list.Select(a => new
                {
                    timestamp       = a.Timestamp,
                    source          = a.Source,
                    severity        = a.Severity.ToString(),
                    message         = a.Message,
                    remoteIp        = a.RemoteIp,
                    remotePort      = a.RemotePort,
                    localPort       = a.LocalPort,
                    pid             = a.Pid,
                    processName     = a.ProcessName,
                    processPath     = a.ProcessPath,
                    trustReason     = a.TrustReason,                     
                    details         = a.Details,
                    isKnownScanner  = a.IsKnownScanner,
                    country         = a.Country,
                    countryCode     = a.CountryCode,
                    isp             = a.Isp,
                    org             = a.Org,        
                    reverseDns      = a.ReverseDns,                    
                    isOutbound      = a.IsOutbound,
                    origin          = a.Origin.ToString(),
                    voie            = string.IsNullOrWhiteSpace(a.Voie) ? NetMonitorEngine.VoieDepuisMessage(a.Message) : a.Voie,
                    voies  = _engine.VoiesDe(a.RemoteIp),
                    ipsumNiveau     = _engine.GetIpsumLevel(a.RemoteIp),
                }).ToList();

                IpcResponse.Json(server, projected);
            }
            catch (Exception ex) { IpcResponse.Error(server, ex.Message); }
        }

        private void HandleClearActiveIntrusions(NamedPipeServerStream server)
        {
            try
            {
                _engine.ClearActiveIntrusions();
                IpcResponse.Ok(server);
            }
            catch (Exception ex) { IpcResponse.Error(server, ex.Message); }
        }

        private void HandleIgnoreIp(string command, NamedPipeServerStream server)
        {
            try
            {
                string ip = command.Substring("ignore-ip ".Length).Trim();

                _engine.IgnoreIp(ip);
                IpcResponse.Ok(server);
            }
            catch (Exception ex) { IpcResponse.Error(server, ex.Message); }
        }

        /// <summary>
        /// Tout ce que NetMonitor sait d'une adresse, pour la fiche « + ».
        /// </summary>
        private void HandleGetIpDetails(string command, NamedPipeServerStream server)
        {
            try
            {
                string ip = command.Substring("get-ip-details ".Length).Trim();
                var d = _engine.GetIpDetails(ip);

                IpcResponse.Json(server, d);
            }
            catch (Exception ex) { IpcResponse.Error(server, ex.Message); }
        }

        /// <summary>
        /// La fiche d'une adresse en PDF : même contenu que la popup, plus la liste
        /// complète des amonts et des avals sous le graphique. Renvoyée en Base64.
        /// </summary>
        private void HandleExportFicheIp(string command, NamedPipeServerStream server)
        {
            try
            {
                string ip = command.Substring("export-fiche-ip ".Length).Trim();
                var d = _engine.GetIpDetails(ip);
                byte[] pdf = PdfFicheIp.Generate(d, Environment.MachineName);
                IpcResponse.Raw(server, Convert.ToBase64String(pdf));
            }
            catch (Exception ex)
            {
                CoreLog.Write("Erreur HandleExportFicheIp : " + ex.Message);
                IpcResponse.Error(server, ex.Message);
            }
        }

        private void HandleGetBlockedIps(NamedPipeServerStream server)
        {
            try
            {
                var list = _engine.GetBlockedIps();

                // ⚠ Projection obligatoire : BlockedIpInfo.Origin est un enum.
                // Sans projection, System.Text.Json le sérialise en entier,
                // ce qui casse la désérialisation côté UI (attendu : string).
                var projected = list.Select(b => new
                {
                    Ip                  = b.Ip,
                    BlockedAt           = b.BlockedAt,
                    Source              = b.Source,
                    Message             = b.Message,
                    Details             = b.Details,
                    Severity            = b.Severity,
                    IsProcess           = b.IsProcess,
                    ProcessPath         = b.ProcessPath,
                    ManualSeverity      = b.ManualSeverity?.ToString(),
                    ManualSeveritySetAt = b.ManualSeveritySetAt,
                    IsKnownScanner      = b.IsKnownScanner,
                    Country             = b.Country,
                    CountryCode         = b.CountryCode,
                    Isp                 = b.Isp,
                    Org                 = b.Org,
                    ReverseDns          = b.ReverseDns,
                    IsOutbound          = b.IsOutbound,
                    Origin              = b.Origin.ToString(),   // ← AJOUT
                    Voie                = _engine.VoieDe(b.Ip),
                    Voies  = _engine.VoiesDe(b.Ip),
                    IpsumNiveau         = _engine.GetIpsumLevel(b.Ip),
                }).ToList();

                IpcResponse.Json(server, projected);
            }
            catch (Exception ex) { IpcResponse.Error(server, ex.Message); }
        }

        private void HandleGetBlockedIpRetries(NamedPipeServerStream server)
        {
            try
            {
                var retries = _engine.GetBlockedIpRetries();

                // On joint avec les infos GeoIP persistées dans BlockedIpInfo.
                // GroupBy : plusieurs entrées peuvent partager le même nom (processus
                // bloqué plusieurs fois) — sinon ToDictionary lève une ArgumentException.
                var blockedDict = _engine.GetBlockedIps()
                    .GroupBy(b => b.Ip, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key,
                                  g => g.OrderByDescending(b => b.BlockedAt).First(),
                                  StringComparer.OrdinalIgnoreCase);

                var projected = retries.Select(r =>
                {
                    blockedDict.TryGetValue(r.Ip, out var info);
                    return new
                    {
                        ip                  = r.Ip,
                        originalDetector    = r.OriginalDetector,
                        blockedAt           = r.BlockedAt,
                        firstRetryAt        = r.FirstRetryAt,
                        lastRetryAt         = r.LastRetryAt,
                        retryCount          = r.RetryCount,
                        severity            = info?.Severity ?? "-",
                        country             = info?.Country,
                        countryCode         = info?.CountryCode,
                        isp                 = info?.Isp,
                        org                 = info?.Org,              
                        reverseDns          = info?.ReverseDns,
                        manualSeverity      = info?.ManualSeverity?.ToString(),
                        manualSeveritySetAt = info?.ManualSeveritySetAt,        
                        isOutbound          = info?.IsOutbound ?? false,
                        origin              = info?.Origin.ToString() ?? "Unknown",
                        voie                = _engine.VoieDe(r.Ip),
                        voies  = _engine.VoiesDe(r.Ip),
                        ipsumNiveau         = _engine.GetIpsumLevel(r.Ip),
                    };
                }).ToList();

                IpcResponse.Json(server, projected);
            }
            catch (Exception ex) { IpcResponse.Error(server, ex.Message); }
        }

        private void HandleClearBlockedIpRetries(NamedPipeServerStream server)
        {
            try
            {
                _engine.ClearBlockedIpRetries();
                IpcResponse.Ok(server);
            }
            catch (Exception ex) { IpcResponse.Error(server, ex.Message); }
        }

        private void HandleBlockIp(string command, NamedPipeServerStream server)
        {
            try
            {
                string payload = command.Substring("block-ip ".Length).Trim();
                var parts = payload.Split('|', 6);   // 6 : l'origine est le dernier champ

                string ip = parts[0].Trim();
                string? source   = parts.Length > 1 ? parts[1] : null;
                string? message  = parts.Length > 2 ? parts[2] : null;
                string? details  = parts.Length > 3 ? parts[3] : null;
                string? severity = parts.Length > 4 ? parts[4] : null;
                string? originTxt = parts.Length > 5 ? parts[5] : null;

                // L'IPC est déclenché uniquement par des actions humaines (UI WPF ou page web)
                // → tout blocage via IPC est par définition manuel, donc forceManual=true.
                bool ok = _engine.BlockIp(ip, out string error, source, message, details, severity,
                                          isAutomatic: false,
                                          forceManual: true,
                                          origin: ParseOrigin(originTxt));
                
                if (ok)
                    IpcResponse.Json(server, new { status = "ok", blocked = true, ip });
                else
                    IpcResponse.Json(server, new { status = "error", blocked = false, ip, message = error });
            }
            catch (Exception ex) { IpcResponse.Error(server, ex.Message); }
        }

        // ═══════════════════════════════════════════════════════════════════════
        //  Handlers *-b64 — payload JSON base64
        //  Chaque méthode décode le payload et délègue à la même logique que
        //  la version legacy, garantissant un comportement identique.
        // ═══════════════════════════════════════════════════════════════════════

        private void HandleBlockIpB64(string command, NamedPipeServerStream server)
        {
            try
            {
                string base64 = command.Substring("block-ip-b64 ".Length).Trim();
                using var doc = TryDecodeB64Json(base64);
                if (doc == null) { IpcResponse.Error(server, "payload b64 invalide"); return; }

                var root = doc.RootElement;
                string ip        = GetJsonString(root, "ip") ?? "";
                string? source   = GetJsonString(root, "source");
                string? message  = GetJsonString(root, "message");
                string? details  = GetJsonString(root, "details");
                string? severity = GetJsonString(root, "severity");
                string? originTxt = GetJsonString(root, "origin");

                // IPC = toujours action humaine → forceManual=true (comme la version legacy)
                bool ok = _engine.BlockIp(ip, out string error, source, message, details, severity,
                                          isAutomatic: false,
                                          forceManual: true,
                                          origin: ParseOrigin(originTxt));

                if (ok)
                    IpcResponse.Json(server, new { status = "ok", blocked = true, ip });
                else
                    IpcResponse.Json(server, new { status = "error", blocked = false, ip, message = error });
            }
            catch (Exception ex) { IpcResponse.Error(server, ex.Message); }
        }

        private void HandleSetWebConfigB64(string command, NamedPipeServerStream server)
        {
            try
            {
                string base64 = command.Substring("set-web-config-b64 ".Length).Trim();
                using var doc = TryDecodeB64Json(base64);
                if (doc == null) { IpcResponse.Error(server, "payload b64 invalide"); return; }

                var root = doc.RootElement;
                bool enabled      = GetJsonBool(root, "enabled");
                int port          = GetJsonInt(root, "port");
                string username   = GetJsonString(root, "username") ?? "";
                string password   = GetJsonString(root, "password") ?? "";

                _settings.WebEnabled  = enabled;
                _settings.WebPort     = port;
                _settings.WebUsername = username;
                _settings.WebPassword = password;

                _settings.SaveWeb();
                Program.RestartWebServer();

                CoreLog.Write($"IPC : config WebServer mise à jour via b64 (enabled={enabled}, port={port})");
                IpcResponse.Ok(server);
            }
            catch (Exception ex) { IpcResponse.Error(server, ex.Message); }
        }

        private void HandleAddPatternB64(string command, NamedPipeServerStream server)
        {
            try
            {
                string base64 = command.Substring("add-pattern-b64 ".Length).Trim();
                using var doc = TryDecodeB64Json(base64);
                if (doc == null) { IpcResponse.Error(server, "payload b64 invalide"); return; }

                var root = doc.RootElement;
                string list  = GetJsonString(root, "list") ?? "";
                string value = GetJsonString(root, "value") ?? "";

                bool ok = _settings.AddPattern(list, value);

                if (!ok)
                {
                    IpcResponse.Json(server, new { status = "error", list, value, message = "liste inconnue ou valeur vide" });
                    return;
                }

                _engine.ReloadConfig();
                int reclassified = _engine.ReclassifyBlockedIpsByPattern(value);

                IpcResponse.Json(server, new
                {
                    status = "ok",
                    list,
                    value,
                    reclassified,
                    message = reclassified > 0
                        ? $"{reclassified} IP(s) bloquée(s) mise(s) à jour"
                        : "pattern ajouté (aucune IP existante affectée)"
                });
            }
            catch (Exception ex) { IpcResponse.Error(server, ex.Message); }
        }

        private void HandleSetManualSeverityB64(string command, NamedPipeServerStream server)
        {
            try
            {
                string base64 = command.Substring("set-manual-severity-b64 ".Length).Trim();
                using var doc = TryDecodeB64Json(base64);
                if (doc == null) { IpcResponse.Error(server, "payload b64 invalide"); return; }

                var root = doc.RootElement;
                string ip = GetJsonString(root, "ip") ?? "";
                string? sevStr = GetJsonString(root, "severity");

                if (string.IsNullOrWhiteSpace(ip)) { IpcResponse.Error(server, "ip manquante"); return; }

                // "auto" ou null → effacer l'override
                if (string.IsNullOrWhiteSpace(sevStr) || sevStr.Equals("auto", StringComparison.OrdinalIgnoreCase))
                {
                    bool ok = _engine.SetManualSeverity(ip, null);
                    IpcResponse.Json(server, new { status = ok ? "ok" : "error", ip, manualSeverity = (string?)null });
                    return;
                }

                if (!Enum.TryParse<Severity>(sevStr, ignoreCase: true, out var sev))
                {
                    IpcResponse.Error(server, "sévérité invalide");
                    return;
                }

                bool ok2 = _engine.SetManualSeverity(ip, sev);
                IpcResponse.Json(server, new { status = ok2 ? "ok" : "error", ip, manualSeverity = sev.ToString() });
            }
            catch (Exception ex) { IpcResponse.Error(server, ex.Message); }
        }

        private void HandleSetHistoryOriginB64(string command, NamedPipeServerStream server)
        {
            try
            {
                string base64 = command.Substring("set-history-origin-b64 ".Length).Trim();
                using var doc = TryDecodeB64Json(base64);
                if (doc == null) { IpcResponse.Error(server, "payload b64 invalide"); return; }

                var root = doc.RootElement;
                string ip     = GetJsonString(root, "ip") ?? "";
                string origin = GetJsonString(root, "origin") ?? "auto";

                if (string.IsNullOrWhiteSpace(ip))
                {
                    IpcResponse.Error(server, "ip manquante");
                    return;
                }

                bool ok = _engine.SetHistoryOrigin(ip, origin);
                IpcResponse.Json(server, new
                {
                    status = ok ? "ok" : "error",
                    ip,
                    origin
                });
            }
            catch (Exception ex)
            {
                CoreLog.Error("Erreur HandleSetHistoryOriginB64 : " + ex.Message);
                IpcResponse.Error(server, ex.Message);
            }
        }

        private void HandleSetBlockedIpOriginB64(string command, NamedPipeServerStream server)        {
            try
            {
                string base64 = command.Substring("set-blocked-ip-origin-b64 ".Length).Trim();
                using var doc = TryDecodeB64Json(base64);
                if (doc == null) { IpcResponse.Error(server, "payload b64 invalide"); return; }

                var root = doc.RootElement;
                string ip     = GetJsonString(root, "ip") ?? "";
                string origin = GetJsonString(root, "origin") ?? "auto";

                if (string.IsNullOrWhiteSpace(ip))
                {
                    IpcResponse.Error(server, "ip manquante");
                    return;
                }

                bool ok = _engine.SetBlockedIpOrigin(ip, origin);
                IpcResponse.Json(server, new
                {
                    status = ok ? "ok" : "error",
                    ip,
                    origin
                });
            }
            catch (Exception ex)
            {
                CoreLog.Error("Erreur HandleSetBlockedIpOriginB64 : " + ex.Message);
                IpcResponse.Error(server, ex.Message);
            }
        }

        private void HandleToggleWhitelistEntryB64(string command, NamedPipeServerStream server)
        {
            try
            {
                string base64 = command.Substring("toggle-whitelist-entry-b64 ".Length).Trim();
                using var doc = TryDecodeB64Json(base64);
                if (doc == null) { IpcResponse.Error(server, "payload b64 invalide"); return; }

                var root = doc.RootElement;
                string path      = GetJsonString(root, "path") ?? "";
                bool enabled     = GetJsonBool(root, "enabled");

                bool ok = _engine.SetWhitelistEntryEnabled(path, enabled);
                IpcResponse.Json(server, new { status = ok ? "ok" : "error", toggled = ok, path, enabled });
            }
            catch (Exception ex) { IpcResponse.Error(server, ex.Message); }
        }

        private void HandleUnblockIp(string command, NamedPipeServerStream server)
        {
            try
            {
                string ip = command.Substring("unblock-ip ".Length).Trim();
                bool ok = _engine.UnblockIp(ip);
                IpcResponse.Json(server, new { status = ok ? "ok" : "error", unblocked = ok, ip });
            }
            catch (Exception ex) { IpcResponse.Error(server, ex.Message); }
        }
        
        private void HandleGetAudit(NamedPipeServerStream server)
        {
            try
            {
                var list = _engine.GetAuditHistory();
                var projected = list.Select(a => new
                {
                    timestamp       = a.Timestamp,
                    source          = a.Source,
                    severity        = a.Severity.ToString(),
                    message         = a.Message,
                    remoteIp        = a.RemoteIp,
                    remotePort      = a.RemotePort,
                    localPort       = a.LocalPort,
                    pid             = a.Pid,
                    processName     = a.ProcessName,
                    processPath     = a.ProcessPath,
                    trustReason     = a.TrustReason,                     
                    details         = a.Details,
                    isKnownScanner  = a.IsKnownScanner,
                    org             = a.Org,         
                    reverseDns      = a.ReverseDns,               
                    isOutbound      = a.IsOutbound,
                    origin          = a.Origin.ToString(),
                    voie            = string.IsNullOrWhiteSpace(a.Voie) ? NetMonitorEngine.VoieDepuisMessage(a.Message) : a.Voie,
                    voies  = _engine.VoiesDe(a.RemoteIp),
                    ipsumNiveau     = _engine.GetIpsumLevel(a.RemoteIp),
                }).ToList();
                IpcResponse.Json(server, projected);
            }
            catch (Exception ex) { IpcResponse.Error(server, ex.Message); }
        }

        private void HandleGetAuditGrouped(NamedPipeServerStream server)
        {
            try
            {
                var list = _engine.GetAuditHistoryGrouped();

                // ⚠ Projection obligatoire : AuditGroupedEntry.Severity est un enum.
                // Sans cette projection, System.Text.Json le sérialise en entier (0..3),
                // ce qui casse la désérialisation côté UI (AuditGroupedDto.Severity est string).
                var projected = list.Select(a => new
                {
                    firstSeen      = a.FirstSeen,
                    lastSeen       = a.LastSeen,
                    count          = a.Count,
                    severity       = a.Severity.ToString(),
                    source         = a.Source,
                    remoteIp       = a.RemoteIp,
                    remotePort     = a.RemotePort,
                    localPort      = a.LocalPort,
                    pid            = a.Pid,
                    processName    = a.ProcessName,
                    processPath    = a.ProcessPath,
                    trustReason    = a.TrustReason,
                    details        = a.Details,
                    isKnownScanner = a.IsKnownScanner,
                    country        = a.Country,          
                    countryCode    = a.CountryCode,      
                    isp            = a.Isp,
                    org            = a.Org,            
                    reverseDns     = a.ReverseDns,                                 
                    groupKey       = a.GroupKey,
                    isOutbound     = a.IsOutbound,
                    origin         = a.Origin.ToString(),          
                    trustedList    = a.TrustedListEffective,
                    voie           = _engine.VoieDe(a.RemoteIp),
                    voies  = _engine.VoiesDe(a.RemoteIp),
                    ipsumNiveau    = _engine.GetIpsumLevel(a.RemoteIp),
                }).ToList();

                IpcResponse.Json(server, projected);
            }
            catch (Exception ex) { IpcResponse.Error(server, ex.Message); }
        }

        private void HandleClearAudit(NamedPipeServerStream server)
        {
            try
            {
                _engine.ClearAudit();
                IpcResponse.Ok(server);
            }
            catch (Exception ex) { IpcResponse.Error(server, ex.Message); }
        }
        
        private void HandleExportPdf(NamedPipeServerStream server)
        {
            HandleExportPdf(server, null);
        }

        /// <summary>
        /// Export PDF. <paramref name="sectionsDemandees"/> est la liste transmise par
        /// l appelant — « blocked,retries,history,audit,whitelist ». Vide ou nulle :
        /// toutes les sections.
        /// </summary>
        private void HandleExportPdf(NamedPipeServerStream server, string? sectionsDemandees)
        {
            try
            {
                var sections = ParseSections(sectionsDemandees);

                byte[] pdfBytes = PdfExporter.GenerateReport(
                    Environment.MachineName,
                    _engine.GetAlerts(),
                    _engine.GetBlockedIps(),
                    _engine.GetAuditHistory(),
                    _engine.GetBlockedIpRetries(),
                    _engine.GetWhitelistEntries(),
                    Task.Run(() => _engine.GetStatsAsync()).Result,
                    sections);

                // On renvoie le PDF encodé en Base64 pour passer dans le pipe
                string base64 = Convert.ToBase64String(pdfBytes);
                IpcResponse.Raw(server, base64);
            }
            catch (Exception ex)
            {
                CoreLog.Write("Erreur HandleExportPdf : " + ex.Message);
                IpcResponse.Error(server, ex.Message);
            }
        }

        /// <summary>
        /// Traduit « blocked,audit » en sections. Une valeur inconnue est ignorée ;
        /// une liste vide vaut « tout ».
        /// </summary>
        private static List<PdfSection> ParseSections(string? valeur)
        {
            if (string.IsNullOrWhiteSpace(valeur))
                return Enum.GetValues<PdfSection>().ToList();

            var trouvees = new List<PdfSection>();

            foreach (string morceau in valeur.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (Enum.TryParse<PdfSection>(morceau, ignoreCase: true, out var section) && !trouvees.Contains(section))
                    trouvees.Add(section);
            }

            return trouvees.Count > 0 ? trouvees : Enum.GetValues<PdfSection>().ToList();
        }
        
        private void HandleGetStats(NamedPipeServerStream server)
        {
            try
            {
                var stats = Task.Run(() => _engine.GetStatsAsync()).Result;
                IpcResponse.Json(server, stats);
            }
            catch (Exception ex) { IpcResponse.Error(server, ex.Message); }
        }
        
        private void HandleGetPendingProcesses(NamedPipeServerStream server)
        {
            try
            {
                var list = _engine.GetPendingProcesses();
                var projected = list.Select(p => new
                {
                    processPath = p.ProcessPath,
                    processName = p.ProcessName,
                    trustReason = p.TrustReason,
                    remoteIp    = p.RemoteIp,
                    remotePort  = p.RemotePort,
                    pid         = p.Pid,
                    firstSeen   = p.FirstSeen,
                    lastSeen    = p.LastSeen,
                    count       = p.Count,
                    severity    = p.Severity.ToString(),
                    detector    = p.Detector,
                    origin      = p.Origin.ToString(),
                }).ToList();
                IpcResponse.Json(server, projected);
            }
            catch (Exception ex) { IpcResponse.Error(server, ex.Message); }
        }
        
        private void HandleGetPersistentProblems(NamedPipeServerStream server)
        {
            try
            {
                IpcResponse.Json(server, _engine.GetPersistentProblems());
            }
            catch (Exception ex) { IpcResponse.Error(server, ex.Message); }
        }
        
        private void HandleSetManualSeverity(NamedPipeServerStream server, string command)
        {
            try
            {
                string payload = command.Substring("set-manual-severity ".Length).Trim();

                // Format attendu : "<ip>|<severity|auto>"
                int sep = payload.LastIndexOf('|');
                if (sep <= 0 || sep >= payload.Length - 1)
                {
                    IpcResponse.Error(server, "format invalide");
                    return;
                }

                string ip = payload.Substring(0, sep).Trim();
                string sevStr = payload.Substring(sep + 1).Trim();

                // Auto → efface l'override
                if (sevStr.Equals("auto", StringComparison.OrdinalIgnoreCase))
                {
                    bool ok = _engine.SetManualSeverity(ip, null);
                    IpcResponse.Json(server, new
                    {
                        status = ok ? "ok" : "error",
                        ip,
                        manualSeverity = (string?)null
                    });
                    return;
                }

                // Sinon, on parse l'enum
                if (!Enum.TryParse<Severity>(sevStr, ignoreCase: true, out var sev))
                {
                    IpcResponse.Error(server, "sévérité invalide");
                    return;
                }

                bool ok2 = _engine.SetManualSeverity(ip, sev);
                IpcResponse.Json(server, new
                {
                    status = ok2 ? "ok" : "error",
                    ip,
                    manualSeverity = sev.ToString()
                });
            }
            catch (Exception ex)
            {
                CoreLog.Error("Erreur HandleSetManualSeverity : " + ex.Message);
                IpcResponse.Error(server, ex.Message);
            }
        }
        
        private void HandleAddPattern(string command, NamedPipeServerStream server)
        {
            try
            {
                string payload = command.Substring("add-pattern ".Length).Trim();
                int sep = payload.IndexOf('|');
                if (sep <= 0)
                {
                    IpcResponse.Error(server, "format invalide (attendu: liste|valeur)");
                    return;
                }

                string list = payload.Substring(0, sep).Trim();
                string value = payload.Substring(sep + 1).Trim();

                bool ok = _settings.AddPattern(list, value);

                if (!ok)
                {
                    IpcResponse.Json(server, new
                    {
                        status = "error",
                        list,
                        value,
                        message = "liste inconnue ou valeur vide"
                    });
                    return;
                }

                // 1 seul reload + 1 seule reclassification
                _engine.ReloadConfig();
                int reclassified = _engine.ReclassifyBlockedIpsByPattern(value);

                IpcResponse.Json(server, new
                {
                    status = "ok",
                    list,
                    value,
                    reclassified,
                    message = reclassified > 0
                        ? $"{reclassified} IP(s) bloquée(s) mise(s) à jour"
                        : "pattern ajouté (aucune IP existante affectée)"
                });
            }
            catch (Exception ex)
            {
                CoreLog.Error("Erreur HandleAddPattern : " + ex.Message);
                IpcResponse.Error(server, ex.Message);
            }
        }
        
        private void HandleRevokeTrustedDevices(NamedPipeServerStream server)
        {
            try
            {
                SessionStore.RevokeAllTrustedDevices();
                IpcResponse.Json(server, new { status = "ok", revoked = true });
            }
            catch (Exception ex)
            {
                IpcResponse.Error(server, ex.Message);
            }
        }
        
        private void HandleGetTrustedDevices(NamedPipeServerStream server)
        {
            try
            {
                IpcResponse.Raw(server, SessionStore.GetTrustedDevicesJson());
            }
            catch (Exception ex)
            {
                IpcResponse.Error(server, ex.Message);
            }
        }

        private void HandleRevokeTrustedDevice(NamedPipeServerStream server, string command)
        {
            try
            {
                string fingerprint = command.Substring("revoke-trusted-device ".Length).Trim();

                if (string.IsNullOrWhiteSpace(fingerprint))
                {
                    IpcResponse.Error(server, "fingerprint manquant");
                    return;
                }

                SessionStore.RevokeTrustedDevice(fingerprint);
                IpcResponse.Json(server, new { status = "ok", revoked = true, fingerprint });
            }
            catch (Exception ex)
            {
                IpcResponse.Error(server, ex.Message);
            }
        }                                       
    }
}