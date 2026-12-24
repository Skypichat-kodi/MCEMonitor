using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Channels;
using System.Threading.Tasks;
using NetMonitor.Service.Capture;
using NetMonitor.Service.Detectors;
using NetMonitor.Service.Models;
using NetMonitor.Service.Services;

namespace NetMonitor.Service
{
    public class NetMonitorEngine
    {
        private readonly NetMonitorSettings _settings;
        private readonly List<IConnectionAwareDetector> _connDetectors;
        private readonly List<IDetector> _pktDetectors;
        private readonly DetectorContext _context;
        private readonly EtwConnectionWatcher _etw;
        
        private ThreatIntelService? _threatIntel;
        private TrustedScannerService? _trustedScanners;
        private GeoIpService? _geoIp;
        private AsnInfoService? _asn;
        private EmailDigestScheduler? _emailScheduler;
        private ProcessTrustService? _processTrust;
        private PortGuardService? _portGuard;

        // Microsoft IP ranges + overrides manuels "Safe ?"
        private MicrosoftIpRangeService? _msRanges;
        private AwsIpRangeService? _awsRanges;
        private readonly ConcurrentDictionary<string, DateTime> _manualSafeIps = new();
        
        // Google IP ranges (crawlers officiels)
        private GoogleIpRangeService? _googleRanges;        

        private static readonly string ManualSafeFile = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "MCEMonitor", "NetMonitor", "manual_safe_ips.json");

        private readonly ConcurrentQueue<ConnectionInfo> _recentConnections = new();
        private const int MaxRecentConnections = 1000;
        
        private readonly List<PendingProcessInfo> _pendingProcesses = new();
        private readonly object _pendingLock = new();        

        // Tableau 3 : historique (toutes les alertes)
        private readonly List<IntrusionEvent> _alerts = new();

        // Tableau 1 : intrusions actives (non bloquées)
        private readonly List<IntrusionEvent> _activeIntrusions = new();

        // Tableau 2 : IP bloquées
        private readonly List<BlockedIpInfo> _blockedIps = new();

        private readonly object _alertsLock = new();

        private System.Threading.Timer? _evictTimer;
        private System.Threading.Timer? _autoBlockCleanupTimer;

        // IPs auto-bloquées à retirer des actives après expiration
        private readonly ConcurrentDictionary<string, DateTime> _autoBlockedTempIps = new();

        // Refresh périodique des géolocs anciennes (rotation par lot)
        private DateTime _lastGeoRefresh = DateTime.MinValue;
        private DateTime _lastGeoRefreshCursor = DateTime.MinValue;
        private const int GeoRefreshBatchSize = 50;
        private static readonly TimeSpan GeoRefreshInterval = TimeSpan.FromHours(12);

        private const int AutoBlockVisibilitySeconds = 60;   // ? Ajustable

        /// <summary>
        /// IP dont le blocage automatique vient d'être refusé, et quand. Une plage
        /// critique — Microsoft, Google, Cloudflare — ne peut pas être bloquée : sans
        /// ce garde-fou, chaque paquet d'un scan relançait la tentative et écrivait
        /// deux lignes de journal, noyant le fichier en quelques secondes.
        /// </summary>
        private readonly ConcurrentDictionary<string, DateTime> _refusBlocage = new();

        /// <summary>Durée pendant laquelle on ne retente pas le blocage d'une IP refusée.</summary>
        private const int RefusCooldownSeconds = 600;

        /// <summary>
        /// Réécritures du pare-feu en attente. Une rafale de blocages ou de déblocages —
        /// seize scanners libérés coup sur coup — déclenchait seize reconstructions
        /// complètes des règles, quatre secondes chacune, et une minute d'attente sur
        /// un Q9550. On attend un demi-seconde après la dernière demande, puis on
        /// reconstruit une seule fois, avec la liste finale.
        /// </summary>
        private const int PareFusDelaiMs = 500;

        private readonly object _pareFusVerrou = new();
        private Timer? _pareFusMinuteur;
        private bool _pareFusDemande;

        // Vrai après la libération demandée par le désinstalleur : plus aucune règle
        // ne doit être recréée avant l'arrêt du processus.
        private bool _pareFouLibere;

        /// <summary>
        /// IPs dont le blocage a été reporté faute de géolocalisation, avec la décision
        /// qui en décidera. La première rencontre d'une adresse inconnue ne tranche rien :
        /// l'organisation et le nom inverse — « Shadowserver Foundation », « Microsoft
        /// Corporation », « Hydra Communications » — n'arrivent qu'à l'enrichissement, et
        /// ce sont eux qui décident.
        /// </summary>
        private readonly ConcurrentDictionary<string, (IntrusionEvent Evt, DateTime Quand)> _blocageReporte = new();

        // Dernière recherche du processus pour une IP déjà bloquée (une lecture de
        // la table des sockets au plus toutes les 5 s, pas à chaque paquet).
        private readonly ConcurrentDictionary<string, DateTime> _dernierEssaiProcessus = new();

        /// <summary>
        /// Délai laissé à l'enrichissement pour arriver. Au-delà, on bloque comme
        /// avant : mieux vaut une règle de pare-feu inutile qu'une IP laissée libre.
        /// </summary>
        private const int EnrichissementDelaiSeconds = 30;

        /// <summary>Vrai si le blocage de cette IP a été refusé récemment.</summary>
        private bool BlocageRefuseRecemment(string? ip)
        {
            if (string.IsNullOrWhiteSpace(ip)) return false;
            if (!_refusBlocage.TryGetValue(ip, out DateTime quand)) return false;

            if ((DateTime.UtcNow - quand).TotalSeconds < RefusCooldownSeconds) return true;

            _refusBlocage.TryRemove(ip, out _);
            return false;
        }

        /// <summary>
        /// Demande une réécriture des règles, sans la faire tout de suite.
        ///
        /// Chaque appel repousse l'échéance d'un demi-seconde. Une rafale de blocages ou
        /// de déblocages ne produit donc qu'une seule reconstruction, avec la liste
        /// finale — au lieu d'une par modification.
        /// </summary>
        private void DemanderSyncPareFus()
        {
            if (_pareFouLibere) return;

            lock (_pareFusVerrou)
            {
                _pareFusDemande = true;
                _pareFusMinuteur ??= new Timer(_ => AppliquerSyncPareFus(), null,
                                               Timeout.Infinite, Timeout.Infinite);
                _pareFusMinuteur.Change(PareFusDelaiMs, Timeout.Infinite);
            }
        }

        /// <summary>
        /// Réécrit les règles du pare-feu avec l'état courant des IPs bloquées.
        /// Appelée par le minuteur du report, ou une dernière fois à l'arrêt.
        /// </summary>
        private void AppliquerSyncPareFus()
        {
            if (_pareFouLibere) return;

            lock (_pareFusVerrou)
            {
                if (!_pareFusDemande) return;
                _pareFusDemande = false;
            }

            try
            {
                var ips = GetBlockedIps().Where(b => !b.IsProcess).Select(b => b.Ip).ToList();
                FirewallHelper.SyncFirewallRules(ips);
            }
            catch (Exception ex)
            {
                CoreLog.Warn($"Pare-feu : synchronisation regroupée impossible — {ex.Message}");
            }
        }

        /// <summary>
        /// Programme la décision d'un blocage reporté. On ne compte pas sur un paquet
        /// suivant : une IP peut frapper une rafale en une seconde puis se taire pour
        /// toujours, et elle restait alors dans les actives sans jamais être bloquée.
        /// </summary>
        private void PlanifierDecisionReportee(string ip)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(EnrichissementDelaiSeconds));
                    DeciderBlocageReporte(ip);
                }
                catch (Exception ex)
                {
                    CoreLog.Warn($"[AUTO-BLOCK] décision reportée pour {ip} : {ex.Message}");
                }
            });
        }

        /// <summary>
        /// Ce scanner figure-t-il dans la liste des motifs connus ?
        ///
        /// Le drapeau enregistré sur l'alerte ne suffit pas : il est posé au moment de
        /// l'alerte, souvent avant que le nom inverse ne soit résolu. On relit donc le
        /// nom, l'ISP et l'organisation — ceux de l'événement, puis ceux du cache — pour
        /// que « bloquer les scanners de recherche » s'applique vraiment aux noms de la
        /// liste.
        /// </summary>
        private bool EstScannerConnu(IntrusionEvent evt)
        {
            if (evt.IsKnownScanner) return true;

            var patterns = _settings.ScannerPatterns;

            if (PatternMatcher.MatchesAny(
                    new[] { evt.ReverseDns, evt.Isp, evt.Org },
                    patterns, accepterNomDeFournisseur: true)) return true;

            var gi = string.IsNullOrWhiteSpace(evt.RemoteIp) ? null : _geoIp?.TryGetCached(evt.RemoteIp);
            if (gi != null
                && PatternMatcher.MatchesAny(
                       new[] { gi.ReverseDns, gi.Isp, gi.Org },
                       patterns, accepterNomDeFournisseur: true)) return true;

            return false;
        }

        /// <summary>
        /// Reprend une décision reportée avec ce que l'enrichissement a rapporté :
        /// l'organisation, le nom inverse, les listes officielles. Ce qui était blanc
        /// reste blanc et quitte les actives ; ce qui reste critique est bloqué.
        /// </summary>
        private void DeciderBlocageReporte(string ip)
        {
            if (string.IsNullOrWhiteSpace(ip)) return;
            if (!_blocageReporte.TryRemove(ip, out var enAttente)) return;

            if (!_settings.AutoBlock) return;
            if (FirewallHelper.IsCriticalIp(ip)) return;
            if (_msRanges?.IsMicrosoftIp(ip) == true) return;

            var evt = enAttente.Evt;
            var sev = ReclassifySeverity(ip, evt.Severity, evt.Source, evt.IsKnownScanner);

            if (sev == Severity.Safe || sev == Severity.Whitelisted)
            {
                lock (_alertsLock)
                {
                    evt.Severity = sev;
                    _activeIntrusions.RemoveAll(a =>
                        string.Equals(a.RemoteIp, ip, StringComparison.OrdinalIgnoreCase));
                }

                CoreLog.Info($"[AUTO-BLOCK] {ip} : classée {sev} après enrichissement, pas de blocage");
                return;
            }

            // Un scanner de la liste est bloqué dès que le réglage le demande. Sans
            // cette lecture, « Trusted » ne serait jamais bloquable — la case cochée
            // n'aurait aucun effet sur les IPs reconnues après coup.
            bool scanner = EstScannerConnu(evt);
            if (scanner) evt.IsKnownScanner = true;

            if (scanner && !_settings.BlockKnownScanners) return;
            if (!scanner && !WouldBlockNow(sev)) return;

            if (BlockIp(ip, out string erreur, evt.Source, evt.Message, evt.Details,
                        sev.ToString(), isAutomatic: true, origin: evt.Origin,
                        isOutbound: evt.IsOutbound,
                        voie: string.IsNullOrWhiteSpace(evt.Voie) ? VoieDepuisMessage(evt.Message) : evt.Voie))
            {
                CoreLog.Write($"[AUTO-BLOCK] {ip} bloquée après enrichissement (sévérité : {sev})");
            }
            else
            {
                CoreLog.Warn($"[AUTO-BLOCK] {ip} : blocage impossible après enrichissement — {erreur}");
            }
        }
        
        private PacketCaptureService? _capture;
        private Channel<RawPacket>? _packetChannel;
        private Task? _consumerTask;

        // Exécutable en conflit avec le pilote (anti-cheat noyau), s'il y en a un.
        private string? _conflitProcessus;
        private readonly object _verrouCapture = new();
        private System.Threading.Timer? _conflitTimer;

        private static readonly string BlockedIpsFile = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "MCEMonitor", "NetMonitor", "blocked_ips.json");

        private static readonly string HistoryFile = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "MCEMonitor", "NetMonitor", "alert_history.json"); 

        private static readonly string DataVersionFile = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "MCEMonitor", "NetMonitor", "data_version.txt");

        private const int CurrentDataVersion = 4;

        // Dernier blocage réussi (exposé via /api/summary et les pushs)
        public LastBlockInfo? LastBlock { get; private set; }
        private readonly object _lastBlockLock = new();
        private static readonly System.Text.Json.JsonSerializerOptions JsonFileOpts = new()
        {
            WriteIndented = true,
            Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
        };
                                    
        // Journal d'audit pour les alertes ignorées (whitelist)
        private readonly List<IntrusionEvent> _auditHistory = new();

        // Compteurs de tentatives observées sur des IP déjà bloquées     
        private readonly ConcurrentDictionary<string, BlockedIpRetryInfo> _blockedIpRetries = new();
        private bool _retriesDirty = false;        

        private static readonly string AuditFile = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "MCEMonitor", "NetMonitor", "audit_history.json");
            
        private static readonly string BlockedIpRetriesFile = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "MCEMonitor", "NetMonitor", "blocked_ip_retries.json");            

        private static readonly object _saveBlockedLock = new();
            
        public bool IsRunning => _etw.IsRunning;
        public DateTime LastUpdateTime { get; private set; } = DateTime.MinValue;

        // ------------------------------------------------------------
        //  Sévérité (basée sur les intrusions ACTIVES uniquement)
        // ------------------------------------------------------------
        public string WorstSeverity
        {
            get
            {
                lock (_alertsLock)
                {
                    if (_activeIntrusions.Count == 0) return "ok";

                    if (_activeIntrusions.Any(a => a.Severity == Severity.Critical))
                        return "critical";

                    // ────────────────────────────────────────────────────────
                    //  Ignorer les catégories informatives (Bot, Crawler, Trusted,
                    //  Safe, Whitelist) : ce ne sont PAS des menaces pour l'utilisateur.
                    //  Sans ce filtre, un simple scan de Shodan faisait passer le
                    //  tray en orange pendant 24h.
                    // ────────────────────────────────────────────────────────
                    bool hasRealThreat = _activeIntrusions.Any(a =>
                        a.Severity != Severity.Bot &&
                        a.Severity != Severity.Crawler &&
                        a.Severity != Severity.Trusted &&
                        a.Severity != Severity.Safe &&
                        a.Severity != Severity.Whitelisted);

                    return hasRealThreat ? "warning" : "ok";
                }
            }
        }

        // ------------------------------------------------------------
        //  Problèmes actifs (pour le Tray : tableau 1 seulement)
        // ------------------------------------------------------------
        public List<ProblemItem> GetProblems(int maxItems = 20)
        {
            var problems = new List<ProblemItem>();

            lock (_alertsLock)
            {
                foreach (var a in _activeIntrusions)
                {
                    problems.Add(new ProblemItem
                    {
                        Timestamp = a.Timestamp,
                        Severity = a.Severity == Severity.Critical || a.Severity == Severity.High
                            ? "critical"
                            : "warning",
                        Category = a.Source,
                        Message = a.Message
                    });
                }
            }

            return problems
                .OrderByDescending(p => p.Severity == "critical")
                .ThenByDescending(p => p.Timestamp)
                .Take(maxItems)
                .ToList();
        }

        // ------------------------------------------------------------
        //  Constructeur
        // ------------------------------------------------------------
        public NetMonitorEngine(NetMonitorSettings settings)
        {
            _settings = settings;
            _context = new DetectorContext(settings);
            // Le service ignore tout des réglages : on lui passe des accesseurs
            // plutôt qu'une copie, pour qu'il lise toujours la valeur courante
            // (niveau de la liste) et qu'il puisse enregistrer la date de mise à jour.
            _threatIntel = new ThreatIntelService(
                () => _settings.BlacklistLevel,
                () => _settings.BlacklistLastUpdate,
                dt =>
                {
                    _settings.BlacklistLastUpdate = dt;
                    try
                    {
                        _settings.Save();
                    }
                    catch (Exception ex)
                    {
                        CoreLog.Warn($"ThreatIntel : sauvegarde de la date impossible : {ex.Message}");
                    }
                });
            _trustedScanners = new TrustedScannerService(settings.ScannerPatterns);
            _geoIp = new GeoIpService(settings.GeoIpProvider, settings.GeoIpEnabled, settings.ReverseDnsEnabled);
            _asn  = new AsnInfoService();
            if (settings.EnableProcessTrust)
            {
                _processTrust = new ProcessTrustService();
                _context.ProcessTrust = _processTrust;
                CoreLog.Info("ProcessTrust : activé");
            }            

            _etw = new EtwConnectionWatcher();
            _etw.ConnectionOpened += OnConnectionOpened;

            _connDetectors = new List<IConnectionAwareDetector>
            {
                new PortScanDetector(),
                new BeaconingDetector(),
                new BlacklistIpDetector(_threatIntel),
                new SuspiciousOutboundDetector(),
            };

            if (_processTrust != null)
                _connDetectors.Add(new UntrustedProcessDetector(_processTrust));

            // Liste des détecteurs basés sur les paquets bruts (WinDivert)
            _pktDetectors = new List<IDetector>
            {
                new SynFloodDetector(),
                new IcmpFloodDetector(),
                new DnsSpoofDetector(),
                new BlacklistIpDetector(_threatIntel),      // NOUVEAU (écoute aussi les paquets bruts)
            };
        }

        public void Start()
        {
            _threatIntel?.Start();

            _msRanges = new MicrosoftIpRangeService(_settings.MicrosoftIpRangeEnabled,
                                                     _settings.MicrosoftIpRangeRefreshHours,
                                                     _settings.MicrosoftIpRangeUrl);
                                                     
            _googleRanges = new GoogleIpRangeService(_settings.GoogleIpRangeEnabled,
                                                     _settings.GoogleIpRangeRefreshHours,
                                                     _settings.GoogleIpRangeUrlCommon,
                                                     _settings.GoogleIpRangeUrlSpecial,
                                                     _settings.GoogleIpRangeUrlUser);
            _googleRanges.Start();

            // Plages Amazon : elles servent à lever un faux positif des plages
            // « Microsoft-like », où Amazon possède aussi des adresses.
            _awsRanges = new AwsIpRangeService(_settings.AwsIpRangeEnabled,
                                               _settings.AwsIpRangeRefreshHours,
                                               _settings.AwsIpRangeUrl);
            _awsRanges.Start();

            // Migration des données au démarrage ═══
            MigrateDataIfNeeded();

            // Requalification des entrées d'audit et d'historique enregistrées du temps
            // où toute IP critique était classée Safe. Idempotente : une entrée déjà
            // passée en Bot n'est plus reprise.
            MigrateGoogleSafeToBot();
                                 
            _msRanges.Start();
            LoadManualSafeIps();

            _emailScheduler = new EmailDigestScheduler(_settings);
            _emailScheduler.Start();

            _portGuard = new PortGuardService(_settings);
            _portGuard.Start();

            _etw.Start();
            _evictTimer = new System.Threading.Timer(
                _ => _context.EvictStale(TimeSpan.FromMinutes(30)),
                null,
                TimeSpan.FromMinutes(5),
                TimeSpan.FromMinutes(5));

            // --- Capture WinDivert (désactivable par configuration) ---
            if (_settings.WinDivertEnabled)
                DemarrerCapture();
            else
                CoreLog.Write("Capture WinDivert désactivée par configuration.");

            // Surveillance des exécutables qui refusent un pilote de capture : les
            // anti-cheats noyau (Ricochet pour Call of Duty) bloquent le jeu tant que
            // WinDivert est chargé. La capture est suspendue le temps qu'ils tournent.
            _conflitTimer = new System.Threading.Timer(
                _ => VerifierConflitsPilote(),
                null,
                TimeSpan.FromSeconds(3),
                TimeSpan.FromSeconds(3));

            _autoBlockCleanupTimer = new System.Threading.Timer(
                _ => CleanupAutoBlockedIps(),
                null,
                TimeSpan.FromSeconds(10),
                TimeSpan.FromSeconds(10));            

            CoreLog.Write($"NetMonitorEngine démarré (surveillance ETW{(WinDivertActif ? " + WinDivert" : "")}).");
        }

        // ------------------------------------------------------------------
        //  Capture WinDivert : démarrage, suspension, reprise
        // ------------------------------------------------------------------
        /// <summary>
        /// Ouvre la capture et relance la consommation des paquets.
        ///
        /// Appelée au démarrage, et de nouveau après une suspension pour conflit :
        /// Stop() annule le jeton de la capture et ferme le canal, il faut donc tout
        /// reconstruire plutôt que rappeler Start().
        /// </summary>
        private void DemarrerCapture()
        {
            lock (_verrouCapture)
            {
                if (_capture != null) return;

                _packetChannel = Channel.CreateBounded<RawPacket>(
                    new BoundedChannelOptions(2000) { FullMode = BoundedChannelFullMode.DropOldest });

                _capture = new PacketCaptureService("ip", _packetChannel.Writer);
                _capture.OnError += (s, ex) =>
                {
                    CoreLog.Error($"Erreur capture WinDivert : {ex.Message}");
                    ReportProblem(
                        category: string.IsNullOrEmpty(ex.Source) ? "WinDivert" : ex.Source,
                        message:  ex.Message,
                        severity: "critical");
                };
                _capture.Start();

                _consumerTask = Task.Run(() => ConsumePacketsAsync(_packetChannel.Reader));
            }
        }

        /// <summary>
        /// Suspend la capture et décharge le pilote, le temps qu'un exécutable en
        /// conflit tourne. Le pilote ne doit pas simplement être fermé : il resterait
        /// chargé dans le noyau, et l'anti-cheat refuserait toujours le jeu.
        /// </summary>
        private void SuspendreCapture(string processus)
        {
            lock (_verrouCapture)
            {
                if (_capture == null) return;

                CoreLog.Warn($"[CONFLIT] {processus} détecté : capture suspendue, pilote WinDivert déchargé.");

                _capture.Stop();
                _capture.Dispose();
                _capture = null;

                try { _packetChannel?.Writer.TryComplete(); } catch { }
                _packetChannel = null;
            }

            _conflitProcessus = processus;
        }

        /// <summary>Rallume la capture une fois l'exécutable terminé.</summary>
        private void ReprendreCapture()
        {
            CoreLog.Info($"[CONFLIT] {_conflitProcessus} terminé : capture WinDivert relancée.");

            _conflitProcessus = null;
            DemarrerCapture();
        }

        /// <summary>
        /// Compare les processus en cours à la liste configurée. Suspend la capture au
        /// premier conflit, la reprend quand plus aucun ne tourne.
        /// </summary>
        private void VerifierConflitsPilote()
        {
            try
            {
                if (!_settings.WinDivertEnabled)
                {
                    // Pilote coupé à la main : rien à surveiller.
                    if (_capture != null) SuspendreCapture("configuration");
                    return;
                }

                var cibles = _settings.DriverConflictProcesses;
                string? enCours = null;

                if (cibles != null && cibles.Length > 0)
                {
                    foreach (var processus in System.Diagnostics.Process.GetProcesses())
                    {
                        try
                        {
                            string nom = processus.ProcessName;

                            if (cibles.Any(c => string.Equals(c, nom, StringComparison.OrdinalIgnoreCase) ||
                                                string.Equals(c, nom + ".exe", StringComparison.OrdinalIgnoreCase)))
                            {
                                enCours = nom + ".exe";
                                break;
                            }
                        }
                        catch { /* processus terminé pendant l'énumération */ }
                        finally { processus.Dispose(); }
                    }
                }

                if (enCours != null && _conflitProcessus == null)
                    SuspendreCapture(enCours);
                else if (enCours == null && _conflitProcessus != null)
                    ReprendreCapture();
            }
            catch (Exception ex)
            {
                CoreLog.Warn("[CONFLIT] Surveillance impossible : " + ex.Message);
            }
        }

        /// <summary>Capture en cours, hors conflit.</summary>
        public bool WinDivertActif => _capture != null && _conflitProcessus == null;

        /// <summary>Exécutable qui a fait suspendre la capture, s'il y en a un.</summary>
        public string? ConflitProcessus => _conflitProcessus;

        /// <summary>État lisible par les interfaces : actif, desactive ou conflit.</summary>
        public string WinDivertStatus
            => !_settings.WinDivertEnabled ? "desactive"
             : _conflitProcessus != null ? "conflit"
             : "actif";

        private void CleanupAutoBlockedIps()
        {
            var now = DateTime.UtcNow;

            // ... code existant : nettoyage des IPs auto-bloquées temporaires ...

            var expired = _autoBlockedTempIps
                .Where(kv => kv.Value <= now)
                .Select(kv => kv.Key)
                .ToList();

            if (expired.Count > 0)
            {
                lock (_alertsLock)
                {
                    foreach (var ip in expired)
                    {
                        int removed = _activeIntrusions.RemoveAll(a => a.RemoteIp == ip);
                        _autoBlockedTempIps.TryRemove(ip, out _);
                        if (removed > 0)
                            CoreLog.Debug($"[AUTO-BLOCK] IP {ip} retirée des actives après {AutoBlockVisibilitySeconds}s ({removed} entrée(s))");
                    }
                }
            }

            // ✅ NOUVEAU : purge des retries > 7 jours
            var cutoff = now.AddDays(-7);
            var staleRetries = _blockedIpRetries
                .Where(kv => kv.Value.LastRetryAt < cutoff)
                .Select(kv => kv.Key)
                .ToList();

            if (staleRetries.Count > 0)
            {
                foreach (var ip in staleRetries)
                    _blockedIpRetries.TryRemove(ip, out _);

                CoreLog.Info($"[INTERCEPTIONS] {staleRetries.Count} entrée(s) purgée(s) (> 7 jours)");
                _retriesDirty = true;
            }

            // ✅ NOUVEAU : sauvegarde si nécessaire
            if (_retriesDirty)
                SaveBlockedIpRetries();
                
            // ✅ NOUVEAU : Purge des processus en attente qui n'existent plus
            lock (_pendingLock)
            {
                var deadProcesses = new List<string>();

                // On utilise le 'now' déjà déclaré au début de la méthode
                foreach (var p in _pendingProcesses)
                {
                    // Si le processus est en attente depuis plus de 5 minutes
                    if ((now - p.FirstSeen).TotalMinutes > 5)
                    {
                        bool isAlive = false;
                        if (p.Pid > 0)
                        {
                            try
                            {
                                using var proc = System.Diagnostics.Process.GetProcessById(p.Pid);
                                isAlive = !proc.HasExited;
                            }
                            catch { isAlive = false; }
                        }

                        if (!isAlive)
                            deadProcesses.Add(p.ProcessPath);
                    }
                }

                if (deadProcesses.Count > 0)
                {
                    foreach (var path in deadProcesses)
                        _pendingProcesses.RemoveAll(p => p.ProcessPath == path);
                    
                    CoreLog.Debug($"[PENDING] Purge auto : {deadProcesses.Count} processus mort(s) retiré(s).");
                }
            }
            
            // Refresh périodique des géolocs anciennes (toutes les 12h, lot de 50)
            if (DateTime.UtcNow - _lastGeoRefresh >= GeoRefreshInterval)
            {
                _lastGeoRefresh = DateTime.UtcNow;
                RefreshOldGeoIps();
            }            
        }

        /// <summary>
        /// Refresh périodique des géolocs anciennes, par lots de 50, toutes les 12h.
        ///
        /// Rotation : on prend les 50 IPs dont GeoResolvedAt est le plus ancien,
        /// uniquement celles résolues avant _lastGeoRefreshCursor. Après traitement,
        /// le curseur avance → au bout d'un tour complet, il est réinitialisé.
        ///
        /// Garanties :
        ///   - Aucune IP n'est rafraîchie deux fois avant que toutes les autres
        ///     n'aient eu leur tour.
        ///   - Si le quota API est épuisé, le lot est reporté au prochain cycle.
        ///   - Délai d'1s entre chaque appel (pas de rafale).
        /// </summary>
        private void RefreshOldGeoIps()
        {
            if (_geoIp == null || !_geoIp.IsEnabled) return;
            if (_geoIp.IsQuotaExceeded)
            {
                CoreLog.Debug("[GEOIP-REFRESH] Quota épuisé — lot reporté au prochain cycle");
                return;
            }

            // ✅ Priorité 1 : rattraper les IPs jamais résolues (GeoResolvedAt == null)
            //    (typiquement celles bloquées pendant une période de quota épuisé)
            List<string> missing;
            lock (_alertsLock)
            {
                missing = _blockedIps
                    .Where(b => !b.IsProcess
                                && !string.IsNullOrWhiteSpace(b.Ip)
                                && !b.GeoResolvedAt.HasValue)
                    .Select(b => b.Ip)
                    .Take(GeoRefreshBatchSize)
                    .ToList();
            }

            if (missing.Count > 0)
            {
                CoreLog.Info($"[GEOIP-REFRESH] Priorité : {missing.Count} IP(s) jamais résolue(s) à rattraper");
                _ = Task.Run(async () =>
                {
                    int ok = 0, ko = 0;
                    foreach (var ip in missing)
                    {
                        if (_geoIp.IsQuotaExceeded) { ko = missing.Count - ok; break; }
                        await FinalizeBlockedIpGeoAsync(ip);
                        bool resolved;
                        lock (_alertsLock)
                        {
                            var e = _blockedIps.FirstOrDefault(b => !b.IsProcess
                                && string.Equals(b.Ip, ip, StringComparison.OrdinalIgnoreCase));
                            resolved = e?.GeoResolvedAt.HasValue == true;
                        }
                        if (resolved) ok++; else ko++;
                        await Task.Delay(1000);
                    }
                    CoreLog.Info($"[GEOIP-REFRESH] Rattrapage terminé : {ok} OK, {ko} KO");
                });
                return;   // on ne traite pas le lot "anciennes" ce cycle-ci
            }

            List<string> batch;
            lock (_alertsLock)
            {
                var cursor = _lastGeoRefreshCursor == DateTime.MinValue
                    ? DateTime.UtcNow
                    : _lastGeoRefreshCursor;

                batch = _blockedIps
                    .Where(b => !b.IsProcess
                                && !string.IsNullOrWhiteSpace(b.Ip)
                                && b.GeoResolvedAt.HasValue
                                && b.GeoResolvedAt.Value < cursor)
                    .OrderBy(b => b.GeoResolvedAt)
                    .Take(GeoRefreshBatchSize)
                    .Select(b => b.Ip)
                    .ToList();
            }

            if (batch.Count == 0)
            {
                if (_lastGeoRefreshCursor != DateTime.MinValue)
                {
                    CoreLog.Info("[GEOIP-REFRESH] Tour complet — curseur réinitialisé");
                    _lastGeoRefreshCursor = DateTime.MinValue;
                }
                return;
            }

            CoreLog.Info($"[GEOIP-REFRESH] Lot de {batch.Count} IP(s) à rafraîchir " +
                         $"(curseur: {_lastGeoRefreshCursor:yyyy-MM-dd HH:mm})");

            // Avance le curseur AVANT le traitement async
            _lastGeoRefreshCursor = DateTime.UtcNow;

            _ = Task.Run(async () =>
            {
                int ok = 0, ko = 0, skip = 0;
                foreach (var ip in batch)
                {
                    if (_geoIp.IsQuotaExceeded)
                    {
                        skip = batch.Count - ok - ko;
                        CoreLog.Warn($"[GEOIP-REFRESH] Quota épuisé en cours de lot " +
                                     $"({ok} OK, {ko} KO, {skip} reportée(s))");
                        break;
                    }

                    _geoIp.InvalidateCache(ip);
                    await FinalizeBlockedIpGeoAsync(ip);

                    bool updated;
                    lock (_alertsLock)
                    {
                        var entry = _blockedIps.FirstOrDefault(b =>
                            !b.IsProcess && string.Equals(b.Ip, ip, StringComparison.OrdinalIgnoreCase));
                        updated = entry?.GeoResolvedAt.HasValue == true;
                    }

                    if (updated) ok++; else ko++;
                    await Task.Delay(1000);
                }

                CoreLog.Info($"[GEOIP-REFRESH] Lot terminé : {ok} OK, {ko} KO, {skip} reportée(s)");
            });
        }

        public void Stop()
        {
            CoreLog.Write("NetMonitorEngine.Stop() : démarrage de l'arrêt propre");     
        
            _threatIntel?.Stop();
            _threatIntel?.Dispose();
            _threatIntel = null;

            _msRanges?.Stop();
            _awsRanges?.Stop();
            _awsRanges = null;
            
            _googleRanges?.Stop();
            _googleRanges?.Dispose();
            _googleRanges = null;            

            _emailScheduler?.Stop();
            _emailScheduler?.Dispose();
            _emailScheduler = null;

            _portGuard?.Dispose();
            _portGuard = null;

            _capture?.Stop();
            _packetChannel?.Writer.TryComplete();
            try { _consumerTask?.Wait(TimeSpan.FromSeconds(2)); } catch { }
            _capture?.Dispose();

            _evictTimer?.Dispose();
            _conflitTimer?.Dispose();
            _conflitTimer = null;
            _evictTimer = null;

            _autoBlockCleanupTimer?.Dispose();
            _autoBlockCleanupTimer = null;

            // Une réécriture qui attendait son tour : on l'applique avant de partir,
            // sinon les règles resteraient dans l'état d'avant le dernier changement.
            lock (_pareFusVerrou)
            {
                _pareFusMinuteur?.Dispose();
                _pareFusMinuteur = null;
            }
            if (_pareFusDemande) AppliquerSyncPareFus();
            
            _etw.Stop();

            // Dispose _geoIp en dernier : les appels ResolveAsync() en vol (depuis
            // AddIntrusion ou FinalizeBlockedIpGeoAsync) sont alors terminés ou verront
            // le flag _disposed et abandonneront immédiatement.
            _geoIp?.Dispose();
            _geoIp = null;

            _asn?.Dispose();
            _asn = null;

            CoreLog.Write("NetMonitorEngine arrêté.");
        }

        // ------------------------------------------------------------
        //  Consommation des paquets bruts (WinDivert)
        // ------------------------------------------------------------
        private async Task ConsumePacketsAsync(ChannelReader<RawPacket> reader)
        {
            await foreach (var raw in reader.ReadAllAsync())
            {
                var evt = PacketParser.Parse(raw);
                if (evt == null) continue;

                // Log de debug (seulement si Verbose = true)
                if (CoreLog.Verbose)
                {
                    CoreLog.Debug($"[PKT] {evt.Protocol} {evt.SourceIp}:{evt.SourcePort} -> {evt.DestIp}:{evt.DestPort} (len={evt.Length})");
                }

                // Appel des détecteurs de paquets
                foreach (var det in _pktDetectors)
                {
                    DetectorResult? result = null;
                    try { result = det.Inspect(evt, _context); }
                    catch (Exception ex) { CoreLog.Write($"Détecteur Paquet {det.Name} : {ex.Message}"); }

                    if (result is { IsThreat: true })
                        RaiseIntrusionPacket(det.Name, result, evt);
                }

                // Protection des ports : une connexion entrante que le pare-feu a
                // laissée passer (IP autorisée) laisse une trace dans l'audit.
                TracerConnexionPortProtege(evt);
            }
        }

        // Dernière trace d'un port protégé, par tuple (IP source|port source|port local) :
        // un SYN retransmis (serveur lent) ne doit pas créer une ligne de plus.
        private readonly ConcurrentDictionary<string, DateTime> _dernieresTracesPortGuard = new();

        /// <summary>
        /// Trace dans l'audit une connexion entrante acceptée sur un port protégé
        /// par la table « Protection des ports » : le pare-feu l'a laissée passer
        /// (l'IP source fait partie des autorisations), la capture la voit. Le reste
        /// des informations (pays, FAI, IPsum, pastilles) s'ajoute comme pour toute
        /// alerte via GetAuditHistoryGrouped.
        /// </summary>
        private void TracerConnexionPortProtege(NetworkEvent evt)
        {
            if (_portGuard == null || evt.IsOutbound) return;
            if (evt.Protocol != TransportProtocol.Tcp) return;

            // Seul le SYN d'ouverture : ni les ACK, ni les données, ni les RST.
            bool synSeul = (evt.TcpFlags & 0x02) != 0 && (evt.TcpFlags & 0x10) == 0;
            if (!synSeul) return;

            string? hote = _portGuard.HoteAutorise(evt.DestPort, evt.SourceIp);
            if (hote == null) return;   // ce port n'est pas dans la table

            // hote vide = la source n'est ni le réseau local ni un hôte autorisé :
            // le SYN a été vu par WinDivert avant que le pare-feu ne le jette, ce
            // n'est donc pas une connexion autorisée — pas de trace.
            if (hote.Length == 0) return;

            // Un SYN retransmis dans les 2 s ne crée pas de doublon.
            string cle = $"{evt.SourceIp}|{evt.SourcePort}|{evt.DestPort}";
            var maintenant = DateTime.UtcNow;

            if (_dernieresTracesPortGuard.TryGetValue(cle, out var dernier)
                && (maintenant - dernier).TotalSeconds < 2)
                return;

            _dernieresTracesPortGuard[cle] = maintenant;

            // Au-delà de 2 000 entrées, on fait un petit ménage des vieilles clefs.
            if (_dernieresTracesPortGuard.Count > 2000)
            {
                foreach (var kv in _dernieresTracesPortGuard)
                    if ((maintenant - kv.Value).TotalMinutes > 5)
                        _dernieresTracesPortGuard.TryRemove(kv.Key, out _);
            }

            int pid = SocketOwner.TrouverPid(TransportProtocol.Tcp, evt.DestIp, evt.DestPort, evt.SourceIp, evt.SourcePort);
            string? nomProcessus    = pid > 0 ? ProcessResolver.Resolve(pid) : null;
            string? cheminProcessus = pid > 0 ? ProcessResolver.ResolvePath(pid) : null;

            string libelle = $" (autorisé : {hote})";
            string phrase  = $"Connexion autorisée sur le port {evt.DestPort}{libelle}";

            var geo = _geoIp?.TryGetCached(evt.SourceIp);
            var trace = new IntrusionEvent
            {
                Timestamp   = evt.Timestamp,
                Source      = "PortGuard",
                Severity    = Severity.Safe,
                Message     = phrase,
                RemoteIp    = evt.SourceIp,
                RemotePort  = evt.SourcePort,
                LocalPort   = evt.DestPort,
                Pid         = pid,
                ProcessName = nomProcessus,
                ProcessPath = cheminProcessus,
                TrustReason = phrase,
                Details     = $"{evt.SourceIp}:{evt.SourcePort} → port {evt.DestPort}{libelle}",
                IsOutbound  = false,
                Voie        = "WinDivert"
            };

            // Origine de l'IP (local, Microsoft, blacklist...), comme pour une alerte.
            SeverityScorer.Evaluate(evt.SourceIp, geo?.ReverseDns, geo?.Isp, geo?.Org,
                "PortGuard", trace.Severity, _settings, _googleRanges, _msRanges,
                _threatIntel, out var origin);
            trace.Origin = origin;

            lock (_alertsLock)
            {
                _auditHistory.Add(trace);
                if (_auditHistory.Count > 500) _auditHistory.RemoveAt(0);
            }
            SaveAudit();

            _geoIp?.ResolveInBackground(evt.SourceIp);
            CoreLog.Info($"[PORTGUARD] {phrase}");
        }

        // ------------------------------------------------------------
        //  Connexions récentes
        // ------------------------------------------------------------
        public IReadOnlyList<ConnectionInfo> GetRecentConnections(int max = 300)
            => _recentConnections.Reverse().Take(max).ToList();

        // ------------------------------------------------------------
        //  Tableau 3 : historique
        // ------------------------------------------------------------
        public List<IntrusionEvent> GetAlerts()
        {
            lock (_alertsLock)
            {
                if (_geoIp != null && _geoIp.IsEnabled)
                {
                    foreach (var a in _alerts)
                    {
                        if (string.IsNullOrWhiteSpace(a.RemoteIp)) continue;
                        if (!string.IsNullOrWhiteSpace(a.CountryCode)) continue;

                        var geo = _geoIp.TryGetCached(a.RemoteIp);
                        if (geo != null)
                        {
                            a.Country     = geo.Country;
                            a.CountryCode = geo.CountryCode;
                            a.Isp         = geo.Isp;
                            a.Org         = geo.Org;        
                            a.ReverseDns  = geo.ReverseDns; 
                        }
                        else
                        {
                            _geoIp.ResolveInBackground(a.RemoteIp);
                        }
                    }
                }
                return _alerts.ToList();
            }
        }

        public void ClearAlerts()
        {
            lock (_alertsLock) _alerts.Clear();
            SaveHistory();
            CoreLog.Info("Historique des intrusions vidé");
        }

        // ------------------------------------------------------------
        //  Tableau 1 : intrusions actives
        // ------------------------------------------------------------
        public List<IntrusionEvent> GetActiveIntrusions()
        {
            lock (_alertsLock)
            {
                if (_geoIp != null && _geoIp.IsEnabled)
                {
                    foreach (var a in _activeIntrusions)
                    {
                        if (string.IsNullOrWhiteSpace(a.RemoteIp)) continue;
                        if (!string.IsNullOrWhiteSpace(a.CountryCode)) continue;

                        var geo = _geoIp.TryGetCached(a.RemoteIp);
                        if (geo != null)
                        {
                            a.Country     = geo.Country;
                            a.CountryCode = geo.CountryCode;
                            a.Isp         = geo.Isp;
                            a.Org         = geo.Org;        
                            a.ReverseDns  = geo.ReverseDns; 
                        }
                        else
                        {
                            _geoIp.ResolveInBackground(a.RemoteIp);
                        }
                    }
                }
                return _activeIntrusions.ToList();
            }
        }

        public void ClearActiveIntrusions()
        {
            int retirees;

            lock (_alertsLock)
            {
                _activeIntrusions.Clear();

                // « Actives » veut dire « moins de 24 h » : LoadHistory reconstruit
                // cette liste depuis l'historique. Sans ce retrait, tout reviendrait au
                // prochain démarrage du service.
                retirees = _alerts.RemoveAll(a => (DateTime.UtcNow - a.Timestamp).TotalHours < 24);
            }

            SaveHistory();

            CoreLog.Info($"Intrusions actives vidées ({retirees} alerte(s) retirée(s) de l'historique)");
        }

        /// <summary>
        /// Retire une IP du tableau des intrusions actives, sans la bloquer ni la
        /// whitelister. C est un effacement, pas une règle : si la même adresse revient,
        /// elle réapparaîtra dans le tableau.
        /// </summary>
        public void IgnoreIp(string ip)
        {
            if (string.IsNullOrWhiteSpace(ip)) return;

            int retirees;

            lock (_alertsLock)
            {
                retirees = _activeIntrusions.RemoveAll(a =>
                    string.Equals(a.RemoteIp, ip, StringComparison.OrdinalIgnoreCase));

                // L'historique porte les mêmes alertes : sans ce retrait, elles
                // seraient restaurées au prochain démarrage du service, et la ligne
                // ignorerait l'effacement.
                _alerts.RemoveAll(a => string.Equals(a.RemoteIp, ip, StringComparison.OrdinalIgnoreCase));
            }

            SaveHistory();

            CoreLog.Info($"[IGNORE] {ip} retirée des intrusions actives ({retirees} ligne(s))");
        }

        // ------------------------------------------------------------
        //  Tableau 2 : IP bloquées
        // ------------------------------------------------------------
        public List<BlockedIpInfo> GetBlockedIps()
        {
            lock (_alertsLock)
            {
                // Garantie de cohérence : si un override manuel existe, Severity DOIT
                // refléter cet override. Évite toute incohérence entre la donnée
                // persistée et ce qui est affiché.
                foreach (var b in _blockedIps)
                {
                    if (b.ManualSeverity.HasValue)
                    {
                        string expected = b.ManualSeverity.Value.ToString();
                        if (b.Severity != expected)
                        {
                            CoreLog.Warn($"[SEVERITY] Incohérence {b.Ip} : " +
                                         $"Severity='{b.Severity}' vs Manual='{expected}' → correction");
                            b.Severity = expected;
                        }
                    }
                }
                return _blockedIps.ToList();
            }
        }

        public List<BlockedIpRetryInfo> GetBlockedIpRetries()
        {
            return _blockedIpRetries.Values
                .OrderByDescending(r => r.RetryCount)
                .ThenByDescending(r => r.LastRetryAt)
                .ToList();
        }

        /// <summary>
        /// Rassemble tout ce que le moteur sait d'une adresse, pour la fiche « + » :
        /// blocage, tentatives, historique d'alertes, géolocalisation, listes.
        /// </summary>
        public IpDetails GetIpDetails(string? adresse)
        {
            string ip = (adresse ?? "").Trim();
            var d = new IpDetails { Ip = ip };

            if (ip.Length == 0) return d;

            var comparaison = StringComparer.OrdinalIgnoreCase;

            lock (_alertsLock)
            {
                var bloque = _blockedIps.FirstOrDefault(b =>
                    !b.IsProcess && comparaison.Equals(b.Ip, ip));

                if (bloque != null)
                {
                    d.EstBloquee          = true;
                    d.BloqueeLe           = bloque.BlockedAt;
                    d.BloquePar           = bloque.Source;
                    d.SeveriteBloquee     = bloque.Severity;
                    d.OrigineBloquee      = bloque.Origin.ToString();
                    d.Origine             = bloque.Origin.ToString();
                    d.RaisonBlocage       = bloque.Message;
                    d.DetailsBlocage      = bloque.Details;
                    d.SeveriteManuelle    = bloque.ManualSeverity?.ToString();
                    d.SeveriteManuelleLe  = bloque.ManualSeveritySetAt;
                    d.EstScannerConnu     = bloque.IsKnownScanner;
                    d.EstSortant          = bloque.IsOutbound;

                    d.Pays         = bloque.Country;
                    d.CodePays     = bloque.CountryCode;
                    d.Ville        = bloque.City;
                    d.Fai          = bloque.Isp;
                    d.Organisation = bloque.Org;
                    d.NomInverse   = bloque.ReverseDns;
                    d.ResoluLe     = bloque.GeoResolvedAt;
                }

                var alertes = _alerts
                    .Where(a => comparaison.Equals(a.RemoteIp, ip))
                    .ToList();

                // Les alertes ignorées (whitelist, Safe, liste de confiance) vivent
                // dans _auditHistory, pas dans _alerts : sans les lire ici, une IP
                // d’« Alertes ignorées » n’avait ni processus ni ports dans sa fiche.
                var ignorees = _auditHistory
                    .Where(a => comparaison.Equals(a.RemoteIp, ip))
                    .ToList();

                d.NombreAlertes  = alertes.Count;
                d.NombreIgnorees = ignorees.Count;

                var evenements = alertes.Concat(ignorees)
                    .OrderByDescending(a => a.Timestamp)
                    .ToList();

                if (evenements.Count > 0)
                {
                    var derniere = evenements[0];

                    d.PremiereVue      = evenements.Min(a => a.Timestamp);
                    d.DerniereVue      = derniere.Timestamp;
                    d.DerniereSeverite = derniere.Severity.ToString();

                    // L'origine du dernier événement ne sert QUE si l'IP n'est pas
                    // bloquée : pour une IP bloquée, seule l'origine du blocage fait foi
                    // — les événements anciens gardent l'origine qu'ils avaient à leur
                    // date (un Blacklist retiré de la liste depuis, par exemple).
                    if (!d.EstBloquee
                        && (string.IsNullOrWhiteSpace(d.Origine) || d.Origine == IpOrigin.Unknown.ToString()))
                    {
                        if (derniere.Origin != IpOrigin.Unknown)
                            d.Origine = derniere.Origin.ToString();
                    }
                    d.DernierDetecteur = derniere.Source;
                    d.DerniereRaison   = derniere.Message;
                    d.Voie             = string.IsNullOrWhiteSpace(derniere.Voie)
                        ? evenements.Select(a => a.Voie).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? ""
                        : derniere.Voie;

                    // Alertes d'avant le champ Voie : la voie se devine au texte
                    // (« Connexion … » = ETW, « Trafic … / Réponse … » = WinDivert).
                    if (d.Voie.Length == 0)
                    {
                        foreach (var a in evenements)
                        {
                            d.Voie = VoieDepuisMessage(a.Message);
                            if (d.Voie.Length > 0) break;
                        }
                    }

                    // Toutes les voies de l'adresse : la fiche affiche les deux logos
                    // quand elle a été vue par ETW et par WinDivert.
                    d.Voies = evenements
                        .Select(a => string.IsNullOrWhiteSpace(a.Voie) ? VoieDepuisMessage(a.Message) : a.Voie)
                        .Where(v => v.Length > 0)
                        .Distinct(comparaison)
                        .OrderBy(v => string.Equals(v, "ETW", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                        .ToList();

                    // Voie du blocage (l'alerte d'origine peut avoir quitté l'historique)
                    { string vBloque = bloque == null ? ""
                        : (string.IsNullOrWhiteSpace(bloque.Voie) ? VoieDepuisMessage(bloque.Message) : bloque.Voie);
                      if (vBloque.Length > 0 && !d.Voies.Contains(vBloque, comparaison)) d.Voies.Add(vBloque); }
                    d.EstSortant       = d.EstSortant || derniere.IsOutbound;
                    d.EstReponse       = d.EstReponse || derniere.EstReponse;
                    d.EstScannerConnu  = d.EstScannerConnu || derniere.IsKnownScanner;

                    d.Processus = evenements
                        .Where(a => !string.IsNullOrWhiteSpace(a.ProcessName)
                                 && a.ProcessName != "Network Packet")
                        .Select(a => a.ProcessName!)
                        .Distinct(comparaison)
                        .ToList();

                    // Ports observés : le dernier et la liste de ceux qu'on a vus.
                    d.DernierPortDistant = derniere.RemotePort;
                    d.DernierPortLocal   = derniere.LocalPort;

                    d.PortsDistants = evenements.Select(a => a.RemotePort)
                                                .Where(p => p > 0).Distinct().OrderBy(p => p).ToList();
                    d.PortsLocaux   = evenements.Select(a => a.LocalPort)
                                                .Where(p => p > 0).Distinct().OrderBy(p => p).ToList();

                    // Le processus qui a ouvert la dernière connexion, s'il est connu.
                    d.Pid = derniere.Pid > 0
                        ? derniere.Pid
                        : evenements.Select(a => a.Pid).FirstOrDefault(p => p > 0);
                    d.CheminProcessus = derniere.ProcessPath
                        ?? evenements.Select(a => a.ProcessPath)
                                     .FirstOrDefault(p => !string.IsNullOrWhiteSpace(p));

                    // Ce que l'alerte sait, quand l'IP n'est pas ou plus bloquée.
                    if (string.IsNullOrWhiteSpace(d.Pays))         d.Pays         = derniere.Country;
                    if (string.IsNullOrWhiteSpace(d.CodePays))     d.CodePays     = derniere.CountryCode;
                    if (string.IsNullOrWhiteSpace(d.Fai))          d.Fai          = derniere.Isp;
                    if (string.IsNullOrWhiteSpace(d.Organisation)) d.Organisation = derniere.Org;
                    if (string.IsNullOrWhiteSpace(d.NomInverse))   d.NomInverse   = derniere.ReverseDns;
                }

                d.NombreActives  = _activeIntrusions.Count(a => comparaison.Equals(a.RemoteIp, ip));

                // Voie du blocage même sans alerte en mémoire (historique purgé)
                { string vBloque = bloque == null ? ""
                    : (string.IsNullOrWhiteSpace(bloque.Voie) ? VoieDepuisMessage(bloque.Message) : bloque.Voie);
                  if (vBloque.Length > 0 && !d.Voies.Contains(vBloque, comparaison)) d.Voies.Add(vBloque); }
            }

            if (_blockedIpRetries.TryGetValue(ip, out var tentatives))
            {
                d.Tentatives        = tentatives.RetryCount;
                d.PremiereTentative = tentatives.FirstRetryAt;
                d.DerniereTentative = tentatives.LastRetryAt;
            }

            // Sans alerte en mémoire, les ports se lisent encore dans le texte de
            // détails enregistré avec le blocage — « Port source : 22 -> Port local :
            // 2222 » ou « Port local : 3306 -> Port distant : 42840 ».
            if (d.PortsDistants.Count == 0 && d.PortsLocaux.Count == 0
                && !string.IsNullOrWhiteSpace(d.DetailsBlocage))
            {
                var entrant = System.Text.RegularExpressions.Regex.Match(
                    d.DetailsBlocage, @"Port source\s*:\s*(\d+)\s*->\s*Port local\s*:\s*(\d+)");

                if (entrant.Success)
                {
                    d.DernierPortDistant = int.Parse(entrant.Groups[1].Value);
                    d.DernierPortLocal   = int.Parse(entrant.Groups[2].Value);
                }
                else
                {
                    var sortant = System.Text.RegularExpressions.Regex.Match(
                        d.DetailsBlocage, @"Port local\s*:\s*(\d+)\s*->\s*Port distant\s*:\s*(\d+)");

                    if (sortant.Success)
                    {
                        d.DernierPortLocal   = int.Parse(sortant.Groups[1].Value);
                        d.DernierPortDistant = int.Parse(sortant.Groups[2].Value);
                    }
                }

                if (d.DernierPortDistant > 0) d.PortsDistants.Add(d.DernierPortDistant);
                if (d.DernierPortLocal   > 0) d.PortsLocaux.Add(d.DernierPortLocal);
            }

            // Le cache géographique complète ce que les enregistrements n'ont pas encore.
            var geo = _geoIp?.TryGetCached(ip);
            if (geo != null)
            {
                if (string.IsNullOrWhiteSpace(d.Pays))         d.Pays         = geo.Country;
                if (string.IsNullOrWhiteSpace(d.CodePays))     d.CodePays     = geo.CountryCode;
                if (string.IsNullOrWhiteSpace(d.Ville))        d.Ville        = geo.City;
                if (string.IsNullOrWhiteSpace(d.Fai))          d.Fai          = geo.Isp;
                if (string.IsNullOrWhiteSpace(d.Organisation)) d.Organisation = geo.Org;
                if (string.IsNullOrWhiteSpace(d.NomInverse))   d.NomInverse   = geo.ReverseDns;
                d.ResoluLe ??= geo.ResolvedAt;
            }

            d.SafeManuel = _manualSafeIps.ContainsKey(ip);

            bool scannerConnu = _trustedScanners?.TryGetCached(ip) == true
                || PatternMatcher.MatchesAny(new[] { d.Fai, d.Organisation, d.NomInverse },
                                             _settings.ScannerPatterns,
                                             accepterNomDeFournisseur: true);
            d.EstScannerConnu = d.EstScannerConnu || scannerConnu;

            // Niveau IPsum : nombre de listes noires où l'adresse figure (0 absente).
            d.IpsumNiveau = _threatIntel?.GetIpsumLevel(ip) ?? 0;

            // Le libellé d'IPsum dit le niveau (Critique / Warning / Sain / Inconnu)
            // et non un simple oui/non : une adresse niveau 7+ est rouge, 5-6 orange,
            // 0-4 verte ; sans liste chargée, « inconnu » gris.
            string libelleIpsum;
            string tonIpsum;
            if (_threatIntel == null || !_threatIntel.IpsumCharge)
            {
                libelleIpsum = "Inconnu";
                tonIpsum     = "unknown";
            }
            else if (d.IpsumNiveau >= 7) { libelleIpsum = "Critique"; tonIpsum = "critical"; }
            else if (d.IpsumNiveau >= 5) { libelleIpsum = "Warning";  tonIpsum = "warning";  }
            else if (d.IpsumNiveau > 0)  { libelleIpsum = $"Listé ({d.IpsumNiveau})"; tonIpsum = "ok"; }
            else { libelleIpsum = "Sain"; tonIpsum = "ok"; }

            d.Listes = new List<AppartenanceListe>
            {
                new() { Nom = "IPsum",              Presente = d.IpsumNiveau > 0, Libelle = libelleIpsum, Ton = tonIpsum },
                new() { Nom = "Microsoft",          Presente = _msRanges?.IsMicrosoftIp(ip) == true },
                new() { Nom = "Google",             Presente = _googleRanges?.IsGoogleIp(ip) == true },
                new() { Nom = "Amazon",             Presente = _awsRanges?.IsAwsIp(ip) == true },
            };

            // L'AS de l'adresse et son arbre de voisins : en cache s'il est déjà
            // résolu, sinon résolu en arrière-plan — la fiche ne doit pas attendre
            // RIPE Stat. Un second appel la trouve complète.
            d.As = _asn?.TryGetCached(ip);
            if (d.As == null) _asn?.ResolveInBackground(ip);

            return d;
        }

        public void ClearBlockedIpRetries()
        {
            _blockedIpRetries.Clear();
            SaveBlockedIpRetries();
            CoreLog.Info("Compteurs de tentatives sur IP bloquée vidés");
        }

        private void RegisterBlockedIpRetry(string ip, string? originalDetector, DateTime blockedAt)
        {
            var now = DateTime.UtcNow;

            _blockedIpRetries.AddOrUpdate(
                ip,
                _ => new BlockedIpRetryInfo
                {
                    Ip = ip,
                    OriginalDetector = string.IsNullOrWhiteSpace(originalDetector) ? "-" : originalDetector,
                    BlockedAt = blockedAt,
                    FirstRetryAt = now,
                    LastRetryAt = now,
                    RetryCount = 1
                },
                (_, existing) =>
                {
                    existing.LastRetryAt = now;
                    existing.RetryCount++;
                    return existing;
                });

            _retriesDirty = true;   
        }

        public bool BlockIp(string ip, out string errorMessage,
                            string? source = null, string? message = null,
                            string? details = null, string? severity = null,
                            bool isAutomatic = false,
                            bool forceManual = false,
                            IpOrigin origin = IpOrigin.Unknown,
                            bool isOutbound = false,
                            string? voie = null)
        {
                    errorMessage = "";

            if (string.IsNullOrWhiteSpace(ip))
            {
                errorMessage = "IP vide.";
                return false;
            }

            // Jamais une plage critique (Cloudflare, réseau local) ni une IP de la
            // liste Microsoft officielle : réunir les deux puisque IsCriticalIp ne
            // porte plus Microsoft.
            bool plageProtegee = FirewallHelper.IsCriticalIp(ip)
                              || _msRanges?.IsMicrosoftIp(ip) == true;

            if (plageProtegee && !forceManual)
            {
                errorMessage = $"L'adresse {ip} fait partie d'une plage critique et ne peut pas être bloquée.";
                CoreLog.Warn($"Blocage refusé : {ip} (IP critique, non forcé)");
                return false;
            }

            if (plageProtegee && forceManual)
            {
                CoreLog.Warn($"[FORCE] Blocage manuel d'une IP critique : {ip}");
            }

            bool alreadyBlocked = false;

            //Vérifier si c'est un scanner connu ---
            bool isKnownScanner = false;
            if (_trustedScanners != null && !string.IsNullOrWhiteSpace(ip))
            {
                var known = _trustedScanners.TryGetCached(ip);
                if (known == true) isKnownScanner = true;
            }

            lock (_alertsLock)
            {
                alreadyBlocked = _blockedIps.Any(b => b.Ip == ip);

                if (!alreadyBlocked)
                {
                    _blockedIps.Add(new BlockedIpInfo
                    {
                        Ip              = ip,
                        BlockedAt       = DateTime.UtcNow,
                        Source          = source ?? "",
                        Message         = message ?? "",
                        Details         = details,
                        Severity        = severity ?? "-",
                        IsKnownScanner  = isKnownScanner,
                        IsOutbound      = isOutbound,
                        Voie            = voie ?? "",

                        // L'origine était perdue au blocage : le tableau des IP bloquées
                        // affichait « — » alors que la ligne des intrusions l'indiquait.
                        // Elle vient maintenant de l'événement qui a déclenché le blocage,
                        // ou de l'appelant pour une action manuelle.
                        Origin          = origin
                    });
                }
                _activeIntrusions.RemoveAll(a => a.RemoteIp == ip);
            }

            // Si déjà bloquée : rien de plus à faire
            if (alreadyBlocked)
                return true;

            // La réécriture des règles est différée d'un demi-seconde : une rafale de
            // blocages ne reconstruct plus le pare-feu une fois par adresse.
            DemanderSyncPareFus();

            _context.ForgetIp(ip);
            SaveBlockedIps();
            CoreLog.Info($"IP {ip} bloquée et retirée des intrusions actives");
            
            lock (_lastBlockLock)
            {
                LastBlock = new LastBlockInfo
                {
                    Ip = ip,
                    Detector = source,
                    Timestamp = DateTime.UtcNow,
                    Automatic = isAutomatic
                };
            }

            // Résolution GeoIP en tâche de fond (ne bloque pas le thread ETW)
            _ = Task.Run(() => FinalizeBlockedIpGeoAsync(ip));

            return true;
        }
        
        public bool BlockIp(string ip, string? source, string? message, string? details,
                            IpOrigin origin = IpOrigin.Unknown)
            => BlockIp(ip, out _, source, message, details, null, origin: origin);

        /// <summary>
        /// Résout les informations GeoIP d'une IP bloquée en tâche de fond, puis
        /// met à jour l'entrée dans _blockedIps et persiste sur disque.
        ///
        /// Appelée :
        ///   - après chaque blocage (manuel ou auto) via fire-and-forget
        ///   - au démarrage pour les IPs bloquées sans GeoResolvedAt (backfill)
        ///
        /// Retry : 3 tentatives avec backoff (5s, 10s, 15s) pour absorber
        /// les micro-coupures réseau de l'API ipwho.is.
        ///
        /// ⚠ Le backoff s'applique AUSSI quand la réponse est vide (pas seulement
        ///   en cas d'exception) — sinon les 3 tentatives s'enchaînent en rafale
        ///   et déclenchent le rate-limit de l'API.
        /// </summary>
        private async Task FinalizeBlockedIpGeoAsync(string ip)
        {
            if (string.IsNullOrWhiteSpace(ip)) return;
            if (_geoIp == null || !_geoIp.IsEnabled) return;

            if (_geoIp.IsQuotaExceeded)
            {
                CoreLog.Debug($"[GEOIP] {ip} reportée (quota épuisé)");
                return;
            }
            
            GeoInfo? geo = null;
            string lastReason = "inconnue";

            for (int attempt = 1; attempt <= 3; attempt++)
            {
                if (_geoIp.IsQuotaExceeded)
                {
                    lastReason = "quota épuisé";
                    break;
                }                       
                try
                {
                    var result = await _geoIp.ResolveAsync(ip, includeReverseDns: true);

                    // Succès = CountryCode non vide ET ResolvedAt valide
                    if (result != null &&
                        !string.IsNullOrEmpty(result.CountryCode) &&
                        result.ResolvedAt != DateTime.MinValue)
                    {
                        geo = result;
                        break;
                    }

                    lastReason = result == null
                        ? "réponse nulle"
                        : (result.ResolvedAt == DateTime.MinValue
                            ? "échec API (non caché)"
                            : "CountryCode vide");
                }
                catch (Exception ex)
                {
                    lastReason = ex.Message;
                }

                CoreLog.Warn($"[GEOIP] {ip} tentative {attempt}/3 : {lastReason}");

                if (attempt < 3)
                {
                    try { await Task.Delay(TimeSpan.FromSeconds(5 * attempt)); }
                    catch { }
                }
            }

            if (geo == null)
            {
                CoreLog.Warn($"[GEOIP] {ip} non résolue après 3 tentatives ({lastReason}) " +
                             $"(sera retentée au prochain démarrage)");
                return;
            }

            // Vérifier si c'est un scanner connu ---
            bool isKnownScanner = false;
            if (_trustedScanners != null)
            {
                var known = _trustedScanners.TryGetCached(ip);
                if (known == true)
                {
                    isKnownScanner = true;
                }
                else if (!known.HasValue)
                {
                    _trustedScanners.CheckInBackground(ip);
                }
            }

            // Mise à jour de l'entrée bloquée (une seule fois)
            bool updated = false;
            lock (_alertsLock)
            {
                var entry = _blockedIps.FirstOrDefault(b =>
                    !b.IsProcess && string.Equals(b.Ip, ip, StringComparison.OrdinalIgnoreCase));

                if (entry == null) return;   // l'IP a été débloquée entre-temps

                entry.Country       = geo.Country;
                entry.CountryCode   = geo.CountryCode;
                entry.City          = geo.City;
                entry.Isp           = geo.Isp;
                entry.Org           = geo.Org;
                entry.IsPrivate     = geo.IsPrivate;
                entry.ReverseDns    = geo.ReverseDns;
                entry.GeoResolvedAt = DateTime.UtcNow;

                if (isKnownScanner && !entry.IsKnownScanner)
                    entry.IsKnownScanner = true;

                // ✅ AJOUT : calcul de l'origine dès qu'on a le GeoIP
                var _ = SeverityScorer.Evaluate(
                    ip, geo.ReverseDns, geo.Isp, geo.Org,
                    entry.Source,
                    Enum.TryParse<Severity>(entry.Severity, out var curSev) ? curSev : Severity.Warning,
                    _settings, _googleRanges, _msRanges, _threatIntel,
                    out var computedOrigin);
                entry.Origin = computedOrigin;

                updated = true;
            }

            if (updated)
            {
                SaveBlockedIps();
                CoreLog.Info($"[GEOIP] {ip} enrichie : {geo.Country} ({geo.CountryCode}) — {geo.Isp} " +
                             $"{(isKnownScanner ? "[SCANNER CONNU]" : "")}");
            }
        }

        // ═══════════════════════════════════════════════════════════════════════
        //  Réévaluation globale (migration v3)
        //  Corrige les IPs dégradées en Warning par l'ancienne migration v2.
        // ═══════════════════════════════════════════════════════════════════════

        /// <summary>
        /// Retourne la sévérité de base d'un détecteur donné.
        /// Utilisé pour réévaluer correctement une IP bloquée.
        ///
        /// Pour Blacklist : refait la vraie vérification (l'IP peut avoir été
        /// retirée de la liste entre-temps) → Critical si toujours présente.
        ///
        /// Pour les autres : utilise la sévérité typique du détecteur.
        /// Limite connue : UntrustedProcess peut renvoyer Warning OU High selon
        /// le cas, impossible de le savoir a posteriori sans stocker la valeur
        /// exacte au moment du blocage.
        /// </summary>
        private Severity GetBaseSeverityForDetector(string? source, string? ip)
        {
            if (string.IsNullOrWhiteSpace(source))
                return Severity.Warning;

            // Blacklist : le détecteur a jugé l'IP dangereuse au moment du blocage.
            // Même si elle est retirée plus tard de la liste IPsum, elle reste un
            // risque historique. On retourne Critical par défaut.
            // (On NE vérifie PAS _threatIntel.IsBlacklisted car il n'est pas encore
            // chargé au moment de la migration au démarrage.)
            if (source.Equals("Blacklist", StringComparison.OrdinalIgnoreCase))
                return Severity.Critical;

            // Détecteurs à sévérité fixe
            return source switch
            {
                "PortScan"           => Severity.High,
                "SynFlood"           => Severity.High,
                "IcmpFlood"          => Severity.High,
                "Beaconing"          => Severity.High,
                "SuspiciousOutbound" => Severity.High,
                "DnsSpoof"           => Severity.Warning,
                "UntrustedProcess"   => Severity.Warning,   // approximation
                _                    => Severity.Warning
            };
        }

        /// <summary>
        /// Réévalue la sévérité de TOUTES les IPs bloquées (hors processus)
        /// en utilisant la sévérité de base du détecteur au lieu de tomber
        /// sur Warning par défaut.
        ///
        /// Appelée :
        ///  - Au démarrage (migration SeverityVersion < 3)
        ///  - Optionnellement via IPC (à venir)
        ///
        /// ⚠ Ne touche PAS aux IPs avec un override manuel (ManualSeverity.HasValue).
        /// </summary>
        public int ReevaluateAllBlockedIps() => ReanalyzeBlockedIps().Reclassified;

        /// <summary>
        /// Réanalyse tous les blocages d'IP : recalcule sévérité et origine avec la
        /// blacklist et les réglages du moment, et signale en plus les blocages qui
        /// ne seraient plus décidés aujourd'hui.
        ///
        /// Aucune IP n'est débloquée ici : le service rapporte, l'utilisateur décide.
        /// Les sévérités forcées à la main sont préservées.
        /// </summary>
        public ReevaluationReport ReanalyzeBlockedIps()
        {
            var report = new ReevaluationReport();

            lock (_alertsLock)
            {
                foreach (var b in _blockedIps)
                {
                    if (b.IsProcess) continue;

                    report.Analysed++;

                    if (b.ManualSeverity.HasValue)
                    {
                        report.ManualOverrides++;
                        continue;
                    }

                    var baseSeverity = GetBaseSeverityForDetector(b.Source, b.Ip);

                    var newSeverity = SeverityScorer.Evaluate(
                        b.Ip,
                        b.ReverseDns,
                        b.Isp,
                        b.Org,
                        b.Source,
                        baseSeverity,
                        _settings,
                        _googleRanges,
                        _msRanges,
                        _threatIntel,
                        out var newOrigin);

                    string newStr = newSeverity.ToString();
                    bool originChanged = b.Origin != newOrigin;

                    if (b.Severity != newStr || originChanged)
                    {
                        CoreLog.Info($"[REEVALUATE] {b.Ip} : '{b.Severity}' → '{newStr}', " +
                                     $"origin '{b.Origin}' → '{newOrigin}' " +
                                     $"(détecteur='{b.Source}', base='{baseSeverity}')");
                        b.Severity = newStr;
                        b.Origin   = newOrigin;
                        report.Reclassified++;
                    }

                    // Obsolescence : le blocage ne serait plus décidé aujourd'hui.
                    // On ne juge que si le blocage automatique est actif : sinon
                    // tous les blocages sont volontaires et doivent rester.
                    // Une IP encore blacklistée reste légitime, quel que soit le
                    // réglage : c'est la liste qui la désigne, pas un seuil.
                    bool encoreBlacklistee = _threatIntel?.IsBlacklisted(b.Ip) == true;

                    // Une IP de confiance — liste Microsoft officielle, whitelist
                    // utilisateur, réseau local — ne serait jamais bloquée, quelle que
                    // soit la liste noire : figurer dans IPsum n'est pas un motif quand
                    // l'adresse appartient à Microsoft. Sans cette exception, les
                    // adresses Microsoft déjà bloquées restaient bloquées à vie, alors
                    // que le classement venait de les déclarer Safe.

                    // Un scanner de la liste reste bloqué si le réglage le demande, même
                    // sorti d'IPsum ; et redevient relâchable si le réglage l'autorise.
                    bool scannerConnu = b.IsKnownScanner
                        || PatternMatcher.MatchesAny(
                               new[] { b.ReverseDns, b.Isp, b.Org },
                               _settings.ScannerPatterns, accepterNomDeFournisseur: true);

                    bool verdictDeConfiance = newSeverity == Severity.Safe
                                          || newSeverity == Severity.Whitelisted
                                          || (scannerConnu && !_settings.BlockKnownScanners);

                    bool bloqueraitEncore = WouldBlockNow(newSeverity)
                                         || (scannerConnu && _settings.BlockKnownScanners);

                    // Le réglage des scanners doit valoir dans les deux sens : coché, le
                    // blocage tient même sorti d'IPsum ; décoché, il devient caduc même
                    // encore listé. Sans cette symétrie, la case ne changeait rien aux
                    // IPs déjà bloquées.

                    if (_settings.AutoBlock
                        && (!encoreBlacklistee || verdictDeConfiance)
                        && !bloqueraitEncore)
                    {
                        report.Obsolete.Add(new ObsoleteBlock
                        {
                            Ip       = b.Ip,
                            Severity = newStr,
                            Source   = b.Source,
                            Reason   = verdictDeConfiance
                                ? $"classée {newStr} : ne serait jamais bloquée"
                                : $"plus dans la blacklist, sévérité {newStr} non bloquante"
                        });
                    }
                }
            }

            if (report.Reclassified > 0) SaveBlockedIps();

            CoreLog.Info($"[REEVALUATE] Terminé : {report.Analysed} IP(s) analysée(s), " +
                         $"{report.Reclassified} reclassée(s), {report.Obsolete.Count} obsolète(s), " +
                         $"{report.ManualOverrides} override(s) manuel(s) préservé(s)");

            // Rattrapage de la géolocalisation : les IP bloquées sans géoloc (celles
            // bloquées pendant un quota GeoIP épuisé, par exemple) sont retentées ici,
            // comme au démarrage du service. Sans cela, « Réanalyser les blocages »
            // ne les localisait jamais — il fallait redémarrer le service.
            if (_geoIp != null && _geoIp.IsEnabled && !_geoIp.IsQuotaExceeded)
            {
                List<string> sansGeo;
                lock (_alertsLock)
                {
                    sansGeo = _blockedIps
                        .Where(b => !b.IsProcess
                                    && !b.GeoResolvedAt.HasValue
                                    && !string.IsNullOrWhiteSpace(b.Ip))
                        .Select(b => b.Ip)
                        .Distinct()
                        .ToList();
                }

                if (sansGeo.Count > 0)
                {
                    CoreLog.Info($"[REEVALUATE] {sansGeo.Count} IP(s) sans géolocalisation — rattrapage lancé");
                    _ = Task.Run(async () =>
                    {
                        foreach (string ip in sansGeo)
                        {
                            if (_geoIp.IsQuotaExceeded) break;
                            await FinalizeBlockedIpGeoAsync(ip);
                            await Task.Delay(300);
                        }
                    });
                }
            }

            return report;
        }

        /// <summary>
        /// Répond à la question : cette sévérité déclencherait-elle encore un
        /// blocage automatique avec les réglages en vigueur ?
        /// </summary>
        private bool WouldBlockNow(Severity severity) => severity switch
        {
            Severity.Whitelisted => false,
            Severity.Trusted     => false,
            Severity.Safe        => false,
            Severity.ToCheck     => false,   // jamais bloqué automatiquement
            Severity.Critical    => _settings.AutoBlockCritical,
            Severity.High        => _settings.AutoBlockCritical,
            Severity.Warning     => _settings.AutoBlockWarning,
            Severity.Info        => _settings.AutoBlockWarning,
            Severity.Bot         => _settings.BlockBots,
            Severity.Crawler     => _settings.BlockCrawlers,
            _                    => true     // inconnu : on ne touche pas
        };

        /// <summary>
        /// Force manuellement la sévérité d'une IP bloquée, ou l'efface
        /// pour revenir à l'évaluation automatique via SeverityScorer.
        ///
        /// ⚠ La sévérité manuelle est PERDUE si l'IP est débloquée puis re-bloquée
        /// (attribut du blocage, pas de l'IP).
        /// </summary>
        public bool SetManualSeverity(string ip, Severity? newSeverity)
        {
            if (string.IsNullOrWhiteSpace(ip)) return false;

            BlockedIpInfo? entry;
            lock (_alertsLock)
            {
                entry = _blockedIps.FirstOrDefault(b =>
                    !b.IsProcess && string.Equals(b.Ip, ip, StringComparison.OrdinalIgnoreCase));

                if (entry == null) return false;

                entry.ManualSeverity = newSeverity;
                entry.ManualSeveritySetAt = newSeverity.HasValue ? DateTime.UtcNow : null;

                if (newSeverity.HasValue)
                {
                    // Override manuel → on écrit directement
                    entry.Severity = newSeverity.Value.ToString();
                }
                else
                {
                    var baseSeverity = GetBaseSeverityForDetector(entry.Source, entry.Ip);

                    var autoSev = SeverityScorer.Evaluate(
                        entry.Ip,
                        entry.ReverseDns,
                        entry.Isp,
                        entry.Org,
                        entry.Source,
                        baseSeverity,
                        _settings,
                        _googleRanges,
                        _msRanges,          
                        _threatIntel,       
                        out var autoOrigin); 
                    entry.Severity = autoSev.ToString();
                    entry.Origin = autoOrigin;  
                }
            }

            SaveBlockedIps();

            // Trace les 3 valeurs pour diagnostiquer immédiatement toute incohérence
            var entryAfter = _blockedIps.FirstOrDefault(b =>
                !b.IsProcess && string.Equals(b.Ip, ip, StringComparison.OrdinalIgnoreCase));

            CoreLog.Info(
                $"[SEVERITY] IP {ip} → demandé='{(newSeverity?.ToString() ?? "auto")}', " +
                $"Severity='{entryAfter?.Severity}', " +
                $"ManualSeverity='{entryAfter?.ManualSeverity?.ToString() ?? "null"}'");

            return true;
        }

        /// <summary>
        /// Force manuellement l'origine d'une IP bloquée, ou la recalcule automatiquement.
        ///
        /// ⚠ L'origine manuelle est PERDUE si l'IP est débloquée puis re-bloquée
        /// (attribut du blocage, pas de l'IP).
        /// </summary>
        /// <summary>
        /// Force l'origine d'une entrée d'historique ou d'audit. Jusqu'ici, le bouton
        /// « Forcer l'origine » de l'onglet Historique appelait la méthode des blocages,
        /// qui ne connaît que les IP bloquées : sur une entrée d'audit ordinaire, il ne
        /// pouvait donc rien faire.
        ///
        /// « auto » recalcule l'origine avec les données de l'entrée, sinon la valeur
        /// fournie est appliquée telle quelle.
        /// </summary>
        public bool SetHistoryOrigin(string ip, string origin)
        {
            if (string.IsNullOrWhiteSpace(ip) || string.IsNullOrWhiteSpace(origin)) return false;

            int changed = 0;
            bool auto = string.Equals(origin, "auto", StringComparison.OrdinalIgnoreCase);

            lock (_alertsLock)
            {
                foreach (var evt in _auditHistory.Concat(_alerts).Concat(_activeIntrusions))
                {
                    if (!string.Equals(evt.RemoteIp, ip, StringComparison.OrdinalIgnoreCase)) continue;

                    if (auto)
                    {
                        SeverityScorer.Evaluate(
                            evt.RemoteIp,
                            evt.ReverseDns,
                            evt.Isp,
                            evt.Org,
                            evt.Source,
                            evt.Severity,
                            _settings,
                            _googleRanges,
                            _msRanges,
                            _threatIntel,
                            out var computed);

                        if (evt.Origin != computed) { evt.Origin = computed; changed++; }
                    }
                    else if (Enum.TryParse<IpOrigin>(origin, ignoreCase: true, out var wanted))
                    {
                        if (evt.Origin != wanted) { evt.Origin = wanted; changed++; }
                    }
                }
            }

            if (changed == 0) return false;

            SaveAudit();
            SaveHistory();
            CoreLog.Info($"Origine de {ip} forcée à '{origin}' sur {changed} entrée(s) d'historique");
            return true;
        }

        public bool SetBlockedIpOrigin(string ip, string origin)
        {
            if (string.IsNullOrWhiteSpace(ip) || string.IsNullOrWhiteSpace(origin))
                return false;

            BlockedIpInfo? entry;
            lock (_alertsLock)
            {
                entry = _blockedIps.FirstOrDefault(b =>
                    !b.IsProcess && string.Equals(b.Ip, ip, StringComparison.OrdinalIgnoreCase));

                if (entry == null) return false;

                if (string.Equals(origin, "auto", StringComparison.OrdinalIgnoreCase))
                {
                    // Recalcul auto via SeverityScorer
                    var geo = _geoIp?.TryGetCached(ip);
                    SeverityScorer.Evaluate(
                        ip,
                        geo?.ReverseDns,
                        geo?.Isp,
                        geo?.Org,
                        entry.Source,
                        Enum.TryParse<Severity>(entry.Severity, out var s) ? s : Severity.Warning,
                        _settings,
                        _googleRanges,
                        _msRanges,
                        _threatIntel,
                        out var computed);
                    entry.Origin = computed;
                }
                else if (Enum.TryParse<IpOrigin>(origin, true, out var parsed))
                {
                    entry.Origin = parsed;
                }
                else
                {
                    return false;   // origine invalide
                }
            }

            SaveBlockedIps();
            CoreLog.Info($"[ORIGIN] IP {ip} → '{entry.Origin}' (demandé: {origin})");
            return true;
        }

        public bool UnblockIp(string ip)
        {
            if (string.IsNullOrWhiteSpace(ip)) return false;

            _autoBlockedTempIps.TryRemove(ip, out _);
            _blockedIpRetries.TryRemove(ip, out _);
            SaveBlockedIpRetries();

            bool removed = false;
            lock (_alertsLock)
            {
                removed = _blockedIps.RemoveAll(b => b.Ip == ip) > 0;
            }

            if (!removed) return false;

            // Même report que pour un blocage : seize scanners libérés d'affilée
            // produisent une seule réécriture, un demi-seconde après la dernière.
            DemanderSyncPareFus();

            SaveBlockedIps();
            CoreLog.Info($"IP {ip} débloquée (pare-feu : réécriture demandée)");
            return true;
        }

        // ------------------------------------------------------------
        //  Persistance de l'historique (Problème 1)
        // ------------------------------------------------------------
        /// <summary>
        /// Examine les alertes restaurées, une fois le moteur démarré : à cet instant les
        /// plages Microsoft, Google et Amazon sont chargées, et le cache GeoIP amorcé
        /// depuis l'historique. Juger plus tôt, c'était juger sans les listes — et croire
        /// un drapeau « scanner connu » que la résolution inverse n'avait pas encore posé.
        ///
        /// Une alerte blanchie quitte les actives, une IP bloquable est bloquée d'un coup,
        /// et une IP dont l'identité reste inconnue passe par la décision reportée.
        /// </summary>
        public void ExaminerActives()
        {
            // Appelé trop tôt — avant Start() — les plages officielles sont vides et
            // une IP Microsoft passerait pour une inconnue. On préfère ne rien juger :
            // le prochain démarrage s'en chargera, et le flux normal reste couvert.
            if (_msRanges == null)
            {
                CoreLog.Warn("[DÉMARRAGE] examen des actives demandé avant Start() : " +
                             "plages officielles absentes, examen ignoré");
                return;
            }

            var aBloquer = new List<IntrusionEvent>();
            int ecartees = 0, reportes = 0;

            lock (_alertsLock)
            {
                foreach (var evt in _activeIntrusions.ToList())
                {
                    if (string.IsNullOrWhiteSpace(evt.RemoteIp)) continue;

                    // Microsoft officiel : jamais bloquée, et sa sévérité est Safe — avant
                    // même le reclassement, qui ne sait pas reconnaître toutes ses plages
                    // (4.150.x n'est pas « Microsoft-like »).
                    if (_msRanges?.IsMicrosoftIp(evt.RemoteIp) == true
                        || (evt.TrustedList ?? "").StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase))
                    {
                        evt.Severity = Severity.Safe;
                        _activeIntrusions.Remove(evt);
                        ecartees++;
                        continue;
                    }

                    // Le classement est refait, et non relu : la sévérité enregistrée peut
                    // dater d'un binaire antérieur à la correction, ou d'un drapeau posé
                    // trop tôt.
                    var sev = ReclassifySeverity(evt.RemoteIp, evt.Severity, evt.Source, evt.IsKnownScanner);

                    if (sev == Severity.Safe || sev == Severity.Whitelisted)
                    {
                        evt.Severity = sev;
                        _activeIntrusions.Remove(evt);
                        ecartees++;
                        continue;
                    }

                    // Le classement retenu vaut pour l'affichage aussi : une alerte que
                    // l'examen juge Trusted ne doit pas continuer à se présenter comme
                    // Critical. C'est ainsi qu'une sonde Shadowserver restait affichée en
                    // rouge alors que le moteur la tenait pour un scanner légitime.
                    evt.Severity = sev;

                    if (!_settings.AutoBlock) continue;
                    if (FirewallHelper.IsCriticalIp(evt.RemoteIp)) continue;

                    // Même exigence au démarrage : la case « bloquer les scanners »
                    // s'applique aux noms de la liste, pas au seul drapeau enregistré.
                    bool scanner = EstScannerConnu(evt);
                    if (scanner) evt.IsKnownScanner = true;

                    if (scanner && !_settings.BlockKnownScanners) continue;
                    if (!scanner && !WouldBlockNow(sev)) continue;


                    // Identité encore inconnue : l'enrichissement parlera dans trente
                    // secondes. C'est ainsi qu'un scanner de la liste — ONYPHE, par
                    // exemple — évite le blocage qu'un drapeau périmé lui promettait.
                    if (_geoIp?.TryGetCached(evt.RemoteIp) == null)
                    {
                        if (_blocageReporte.TryAdd(evt.RemoteIp, (evt, DateTime.UtcNow)))
                        {
                            _geoIp?.ResolveInBackground(evt.RemoteIp);
                            PlanifierDecisionReportee(evt.RemoteIp);
                            reportes++;
                        }
                        continue;
                    }

                    // Une même IP peut avoir plusieurs alertes : on ne bloque qu'une fois.
                    if (aBloquer.Any(x => string.Equals(x.RemoteIp, evt.RemoteIp, StringComparison.OrdinalIgnoreCase)))
                        continue;

                    aBloquer.Add(evt);
                }

                foreach (var evt in aBloquer)
                {
                    _blockedIps.Add(new BlockedIpInfo
                    {
                        Ip         = evt.RemoteIp!,
                        BlockedAt  = DateTime.UtcNow,
                        Source     = evt.Source,
                        Message    = evt.Message,
                        Details    = evt.Details,
                        Severity   = evt.Severity.ToString(),
                        IsOutbound = evt.IsOutbound,
                        Origin     = evt.Origin
                    });
                }
            }

            // Une seule réécriture des règles, quel que soit le nombre d'IPs à bloquer.
            if (aBloquer.Count > 0)
            {
                var toutes = _blockedIps.Where(b => !b.IsProcess).Select(b => b.Ip).ToList();
                bool syncOk = FirewallHelper.SyncFirewallRules(toutes);

                foreach (var evt in aBloquer)
                {
                    _activeIntrusions.RemoveAll(a =>
                        string.Equals(a.RemoteIp, evt.RemoteIp, StringComparison.OrdinalIgnoreCase));
                    _context.ForgetIp(evt.RemoteIp!);
                    CoreLog.Info($"[DÉMARRAGE] {evt.RemoteIp} bloquée : alerte restaurée, jamais jugée");
                }

                SaveBlockedIps();

                if (!syncOk)
                    CoreLog.Warn("[DÉMARRAGE] Synchronisation pare-feu incomplète après l'examen des actives");
            }

            if (ecartees > 0)
                CoreLog.Info($"[DÉMARRAGE] {ecartees} alerte(s) blanchie(s) écartée(s) des actives");

            if (reportes > 0)
                CoreLog.Info($"[DÉMARRAGE] {reportes} blocage(s) reporté(s) à l'enrichissement");
        }

        public void LoadHistory()
        {
            try
            {
                if (!File.Exists(HistoryFile))
                {
                    SaveHistory();
                    return;
                }
            var json = File.ReadAllText(HistoryFile);
            var list = System.Text.Json.JsonSerializer.Deserialize<List<IntrusionEvent>>(json, JsonFileOpts);
            if (list == null) return;

            lock (_alertsLock)
            {
                _alerts.Clear();
                _alerts.AddRange(list);

                // On restaure aussi les intrusions actives (moins de 24h) pour l'UI
                _activeIntrusions.Clear();
                _activeIntrusions.AddRange(list.Where(a => (DateTime.UtcNow - a.Timestamp).TotalHours < 24));

                // ? NOUVEAU : retire des actives les IPs déjà bloquées
                // (évite le doublon visuel après un redémarrage rapide)
                var blockedIps = new HashSet<string>(
                    _blockedIps.Select(b => b.Ip),
                    StringComparer.OrdinalIgnoreCase);

                if (blockedIps.Count > 0)
                {
                    int removed = _activeIntrusions.RemoveAll(a =>
                        !string.IsNullOrWhiteSpace(a.RemoteIp) && blockedIps.Contains(a.RemoteIp));

                    if (removed > 0)
                        CoreLog.Info($"LoadHistory : {removed} alerte(s) retirée(s) des actives (IP déjà bloquée)");
                }

                // ? NOUVEAU : migration des blocked_ips sans severity
                // (récupère la sévérité depuis l'historique des alertes)
                int migrated = 0;
                foreach (var b in _blockedIps)
                {
                    if (!string.IsNullOrWhiteSpace(b.Severity) && b.Severity != "-")
                        continue;   // déjà renseignée

                    var original = _alerts.FirstOrDefault(a =>
                        string.Equals(a.RemoteIp, b.Ip, StringComparison.OrdinalIgnoreCase));

                    if (original != null && original.Severity != Severity.Info)
                    {
                        b.Severity = original.Severity.ToString();
                        migrated++;
                    }
                }

                if (migrated > 0)
                {
                    CoreLog.Info($"LoadHistory : {migrated} IP(s) bloquée(s) enrichie(s) avec la sévérité de l'historique");
                }
            }

            // ? SaveBlockedIps est appelé HORS du lock (il prend son propre lock en interne)
            SaveBlockedIps();

            CoreLog.Info($"Historique restauré : {_alerts.Count} alertes, {_activeIntrusions.Count} actives.");

            // ✅ Amorcer le cache GeoIP avec les géolocs déjà connues de l'historique
            //    (évite que GetAlerts() déclenche des résolutions en boucle sur l'UI)
            if (_geoIp != null && _geoIp.IsEnabled)
            {
                int seeded = 0;
                lock (_alertsLock)
                {
                    foreach (var a in _alerts)
                    {
                        if (string.IsNullOrWhiteSpace(a.RemoteIp)) continue;
                        if (string.IsNullOrWhiteSpace(a.CountryCode)) continue;

                        _geoIp.SeedCache(a.RemoteIp, new GeoInfo
                        {
                            Ip          = a.RemoteIp,
                            Country     = a.Country ?? "",
                            CountryCode = a.CountryCode,
                            Isp         = a.Isp ?? "",
                            ResolvedAt  = a.Timestamp   // approximation : la géoloc a été faite au moment de l'alerte
                        });
                        seeded++;
                    }
                }
                if (seeded > 0)
                    CoreLog.Info($"[GEOIP] Cache amorcé : {seeded} IP(s) depuis alert_history.json");
            }

            // Pré-charger les scanners légitimes connus (popule le cache en arrière-plan)
            if (_trustedScanners != null)
            {
                var distinctIps = _alerts
                    .Where(a => !string.IsNullOrWhiteSpace(a.RemoteIp))
                    .Select(a => a.RemoteIp!)
                    .Distinct()
                    .Take(200)
                    .ToList();

                foreach (var ip in distinctIps)
                    _trustedScanners.CheckInBackground(ip);
            }
            
            if (_geoIp != null)
            {
                var distinctIps = _alerts
                    .Where(a => !string.IsNullOrWhiteSpace(a.RemoteIp))
                    .Select(a => a.RemoteIp!)
                    .Distinct()
                    .ToList();

                foreach (var ip in distinctIps)
                    _geoIp.ResolveInBackground(ip);
            }                
        }
        catch (Exception ex) { CoreLog.Warn($"LoadHistory : {ex.Message}"); }
        }

        private void SaveHistory()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(HistoryFile)!);
                List<IntrusionEvent> snapshot;
                lock (_alertsLock) snapshot = _alerts.ToList();

                var json = System.Text.Json.JsonSerializer.Serialize(snapshot, JsonFileOpts);
                File.WriteAllText(HistoryFile, json);
            }
            catch (Exception ex) { CoreLog.Warn($"SaveHistory : {ex.Message}"); }
        }

        /// <summary>
        /// Libère TOUTES les IPs bloquées du pare-feu d'un coup.
        /// ⚠ Les processus bloqués sont conservés (gérés séparément via UnblockProcess).
        /// </summary>
        public bool ClearAllBlockedIps()
        {
            int removedCount;
            lock (_alertsLock)
            {
                removedCount = _blockedIps.RemoveAll(b => !b.IsProcess);
                _autoBlockedTempIps.Clear();
            }

            if (removedCount == 0)
            {
                CoreLog.Info("[CLEAR-ALL] Aucune IP bloquée à libérer.");
                return true;
            }

            CoreLog.Info($"[CLEAR-ALL] {removedCount} IP(s) retirée(s) de la liste interne — nettoyage du pare-feu…");

            // ⚠ On garde la synchro pour être sûr que le pare-feu est propre avant de répondre.
            //   Mais on évite le double appel DeleteAllBlockRules + SyncFirewallRules.
            var remainingIps = GetBlockedIps()
                .Where(b => !b.IsProcess)
                .Select(b => b.Ip)
                .ToList();

            // DeleteAllBlockRules supprime TOUTES les règles NetMonitor-Block-*
            // SyncFirewallRules reconstruit seulement ce qui reste (normalement vide)
            FirewallHelper.DeleteAllBlockRules();
            bool syncOk = FirewallHelper.SyncFirewallRules(remainingIps);

            _blockedIpRetries.Clear();
            SaveBlockedIpRetries();
            SaveBlockedIps();

            CoreLog.Info($"[CLEAR-ALL] {removedCount} IP(s) libérée(s) du pare-feu (sync: {(syncOk ? "OK" : "ÉCHEC")})");

            return syncOk;
        }

        /// <summary>
        /// Remet NetMonitor dans l'état d'une installation neuve : plus aucune IP
        /// bloquée, aucun historique, aucun fichier d'état. Les réglages du serveur
        /// web — port, identifiants, appareils de confiance — ne sont pas touchés,
        /// pas plus que les trois caches de plages, qui sont des listes téléchargées
        /// et non un état : les effacer ne remettrait rien à zéro, seulement à
        /// re-télécharger.
        ///
        /// Le fichier de configuration part avec le reste : le service le relit
        /// ensuite aux valeurs d'usine.
        /// </summary>
        public Dictionary<string, int> ReinitialiserTout()
        {
            var bilan = new Dictionary<string, int>
            {
                ["ipsLiberees"] = 0,
                ["fichiersSupprimes"] = 0
            };

            lock (_alertsLock)
            {
                bilan["ipsLiberees"] = _blockedIps.Count(b => !b.IsProcess);
            }

            // Le pare-feu d'abord : une fois les fichiers effacés, plus rien ne dit
            // quelles règles supprimer.
            ClearAllBlockedIps();

            ClearAlerts();
            ClearActiveIntrusions();
            ClearAudit();
            ClearBlockedIpRetries();
            ClearPersistentProblems();

            _manualSafeIps.Clear();
            _refusBlocage.Clear();
            _blocageReporte.Clear();

            lock (_pendingLock)
            {
                _pendingProcesses.Clear();
            }

            _recentConnections.Clear();

            try
            {
                string? dossier = Path.GetDirectoryName(BlockedIpsFile);

                if (dossier != null && Directory.Exists(dossier))
                {
                    foreach (string fichier in Directory.GetFiles(dossier, "*.json"))
                    {
                        string nom = Path.GetFileName(fichier);

                        // Appareils de confiance : ils appartiennent au serveur web.
                        if (nom.Equals("trusted_devices.json", StringComparison.OrdinalIgnoreCase))
                            continue;

                        // Plages officielles téléchargées : Microsoft, Google, Amazon.
                        if (nom.EndsWith("-ip-ranges.json", StringComparison.OrdinalIgnoreCase))
                            continue;

                        try
                        {
                            File.Delete(fichier);
                            bilan["fichiersSupprimes"]++;
                        }
                        catch (Exception ex)
                        {
                            CoreLog.Warn($"[RESET] {nom} : {ex.Message}");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                CoreLog.Warn("[RESET] Parcours du dossier : " + ex.Message);
            }

            CoreLog.Info($"[RESET] Réinitialisation : {bilan["ipsLiberees"]} IP(s) libérée(s), " +
                         $"{bilan["fichiersSupprimes"]} fichier(s) supprimé(s)");

            return bilan;
        }
        
        // ------------------------------------------------------------
        //  Persistance des IP bloquées
        // ------------------------------------------------------------
        public void LoadBlockedIps()
        {
            try
            {
                if (!File.Exists(BlockedIpsFile))
                {
                    // Crée un fichier vide pour matérialiser l'état (0 IP bloquée)
                    SaveBlockedIps();
                    return;
                }

                var json = File.ReadAllText(BlockedIpsFile);
                var list = System.Text.Json.JsonSerializer.Deserialize<List<BlockedIpInfo>>(json, JsonFileOpts);

                if (list == null || list.Count == 0)
                {
                    // Fichier vide : s'assure qu'il n'y a pas de règles orphelines
                    FirewallHelper.SyncFirewallRules(Enumerable.Empty<string>());
                    return;
                }

                // Mise à jour des anciennes IP bloquées
                if (_trustedScanners != null)
                {
                    foreach (var b in list)
                    {
                        if (!b.IsProcess && !b.IsKnownScanner)
                        {
                            if (_trustedScanners.TryGetCached(b.Ip) == true)
                                b.IsKnownScanner = true;
                        }
                    }
                }
                
                // Déduplication : un même processus a pu être bloqué plusieurs fois avant
                // le correctif de BlockProcess (qui n'effectuait aucune vérification). On ne
                // garde que l'entrée la plus récente par clé — chemin du processus, sinon IP —
                // car les doublons s'affichent en double et font échouer les dictionnaires
                // indexés par nom de processus.
                int avantDedup = list.Count;
                list = list
                    .GroupBy(b => b.IsProcess
                                    ? "P|" + (b.ProcessPath ?? b.Ip)
                                    : "I|" + b.Ip,
                             StringComparer.OrdinalIgnoreCase)
                    .Select(g => g.OrderByDescending(b => b.BlockedAt).First())
                    .ToList();
                int doublonsSupprimes = avantDedup - list.Count;
                if (doublonsSupprimes > 0)
                    CoreLog.Info($"LoadBlockedIps : {doublonsSupprimes} doublon(s) supprimé(s)");

                lock (_alertsLock)
                {
                    _blockedIps.Clear();
                    _blockedIps.AddRange(list);
                }

                // Persiste le nettoyage une seule fois
                if (doublonsSupprimes > 0)
                    SaveBlockedIps();

                // ✅ Amorcer le cache GeoIP avec les géolocs déjà connues
                //    → aucune requête réseau pour ces IPs au démarrage ni ensuite
                if (_geoIp != null && _geoIp.IsEnabled)
                {
                    int seeded = 0;
                    foreach (var b in list)
                    {
                        if (b.IsProcess) continue;
                        if (string.IsNullOrWhiteSpace(b.Ip)) continue;
                        if (!b.GeoResolvedAt.HasValue) continue;
                        if (string.IsNullOrWhiteSpace(b.CountryCode)) continue;

                        _geoIp.SeedCache(b.Ip, new GeoInfo
                        {
                            Ip          = b.Ip,
                            Country     = b.Country ?? "",
                            CountryCode = b.CountryCode,
                            City        = b.City ?? "",
                            Isp         = b.Isp ?? "",
                            Org         = b.Org ?? "",
                            IsPrivate   = b.IsPrivate,
                            ReverseDns  = b.ReverseDns,
                            ResolvedAt  = b.GeoResolvedAt.Value
                        });
                        seeded++;
                    }
                    CoreLog.Info($"[GEOIP] Cache amorcé : {seeded} IP(s) depuis blocked_ips.json");
                }

                CoreLog.Info($"Chargement {list.Count} IP bloquées depuis le fichier");

                // Reconstruit TOUTES les règles d'un coup (migration des anciennes règles
                // individuelles vers les blocs groupés incluse)
                bool syncOk = FirewallHelper.SyncFirewallRules(
                    list.Where(b => !b.IsProcess).Select(b => b.Ip));
                CoreLog.Info($"Sync pare-feu au démarrage : {(syncOk ? "OK" : "ÉCHEC")}");

                // Rétablit les règles des processus bloqués : SyncFirewallRules ne traite
                // que les IP, donc un vidage des règles laisserait ces processus affichés
                // comme bloqués sans aucune règle active.
                FirewallHelper.SyncProcessRules(
                    list.Where(b => b.IsProcess).Select(b => b.ProcessPath ?? ""));

                // ============================================================
                //  Migration one-shot de la sévérité (v3)
                //
                //  Corrige les IPs dégradées en Warning par l'ancienne
                //  migration v2 (qui utilisait b.Severity en base, laquelle
                //  avait déjà été dégradée à Warning → cercle vicieux).
                //
                //  v3 utilise GetBaseSeverityForDetector() qui donne la vraie
                //  sévérité selon le détecteur d'origine (Blacklist = Critical,
                //  PortScan = High, etc.), avec relance réelle de la vérification
                //  Blacklist pour les IPs qui en viennent.
                // ============================================================
                if (_settings.SeverityVersion < 4)
                {
                    CoreLog.Info($"[MIGRATION] SeverityVersion {_settings.SeverityVersion} → 4 (fix Blacklist = Critical)");

                    int reevaluated = ReevaluateAllBlockedIps();

                    _settings.SeverityVersion = 4;
                    _settings.Save();

                    CoreLog.Info($"[MIGRATION] {reevaluated} IP(s) corrigée(s) — passage en v4 terminé");
                }
                                
                // ============================================================
                //  Backfill : résoudre les GeoIP manquants en tâche de fond
                //  (typiquement les IPs bloquées avant la mise à jour, ou
                //   dont la résolution avait échoué précédemment)
                // ============================================================
                List<string> toResolve;
                lock (_alertsLock)
                {
                    toResolve = _blockedIps
                        .Where(b => !b.IsProcess && !b.GeoResolvedAt.HasValue)
                        .Select(b => b.Ip)
                        .Where(i => !string.IsNullOrWhiteSpace(i))
                        .Distinct()
                        .ToList();
                }

                if (toResolve.Count > 0 && _geoIp != null && _geoIp.IsEnabled)
                {
                    CoreLog.Info($"[GEOIP] Backfill au démarrage : {toResolve.Count} IP(s) bloquée(s) à enrichir");
                    _ = Task.Run(async () =>
                    {
                        var opts = new ParallelOptions { MaxDegreeOfParallelism = 3 };
                        try
                        {
                            await Parallel.ForEachAsync(toResolve, opts,
                                async (ip, ct) =>
                                {
                                    await FinalizeBlockedIpGeoAsync(ip);
                                    await Task.Delay(200, ct);  // léger throttle entre IPs
                                });
                            CoreLog.Info($"[GEOIP] Backfill terminé ({toResolve.Count} IP(s) traitée(s))");
                        }
                        catch (Exception ex)
                        {
                            CoreLog.Warn($"[GEOIP] Backfill interrompu : {ex.Message}");
                        }
                    });
                }                
            }
            catch (Exception ex)
            {
                CoreLog.Warn($"LoadBlockedIps : {ex.Message}");
            }
        }

        private void SaveBlockedIps()
        {
            lock (_saveBlockedLock)   // ✅ un seul writer à la fois
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(BlockedIpsFile)!);

                    List<BlockedIpInfo> snapshot;
                    lock (_alertsLock) snapshot = _blockedIps.ToList();

                    var json = System.Text.Json.JsonSerializer.Serialize(snapshot, JsonFileOpts);

                    // ✅ Écriture atomique : tmp + rename → pas de fichier à moitié écrit
                    //    et Windows accepte le Move même si un lecteur (UI) a le fichier ouvert.
                    string tmpFile = BlockedIpsFile + ".tmp";
                    File.WriteAllText(tmpFile, json);

                    // Move avec écrasement (Windows : File.Move(src, dst, overwrite:true) sur .NET 5+)
                    try
                    {
                        File.Move(tmpFile, BlockedIpsFile, overwrite: true);
                    }
                    catch (IOException)
                    {
                        // Fallback : si le rename échoue (antivirus, lecteur lent), on retente
                        // après un court délai, puis on écrit directement en dernier recours.
                        try { Thread.Sleep(50); File.Move(tmpFile, BlockedIpsFile, overwrite: true); }
                        catch (IOException)
                        {
                            File.WriteAllText(BlockedIpsFile, json);
                            try { File.Delete(tmpFile); } catch { }
                        }
                    }
                }
                catch (Exception ex)
                {
                    CoreLog.Warn($"SaveBlockedIps : {ex.Message}");
                }
            }
        }

        public void LoadBlockedIpRetries()
        {
            try
            {
                if (!File.Exists(BlockedIpRetriesFile)) return;

                var json = File.ReadAllText(BlockedIpRetriesFile);
                var list = System.Text.Json.JsonSerializer.Deserialize<List<BlockedIpRetryInfo>>(json, JsonFileOpts);

                if (list == null || list.Count == 0) return;

                // Purge : ne garde que les entrées dont la dernière tentative < 7 jours
                var cutoff = DateTime.UtcNow.AddDays(-7);
                var fresh = list.Where(r => r.LastRetryAt >= cutoff).ToList();

                int purged = list.Count - fresh.Count;

                _blockedIpRetries.Clear();
                foreach (var r in fresh)
                    _blockedIpRetries[r.Ip] = r;

                CoreLog.Info($"Interceptions restaurées : {fresh.Count} entrée(s)" +
                             (purged > 0 ? $" ({purged} expirée(s) purgée(s))" : ""));
            }
            catch (Exception ex)
            {
                CoreLog.Warn($"LoadBlockedIpRetries : {ex.Message}");
            }
        }

        private void SaveBlockedIpRetries()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(BlockedIpRetriesFile)!);

                var snapshot = _blockedIpRetries.Values
                    .OrderByDescending(r => r.LastRetryAt)
                    .ToList();

                var json = System.Text.Json.JsonSerializer.Serialize(snapshot, JsonFileOpts);

                File.WriteAllText(BlockedIpRetriesFile, json);
                _retriesDirty = false;
            }
            catch (Exception ex)
            {
                CoreLog.Warn($"SaveBlockedIpRetries : {ex.Message}");
            }
        }

        // ------------------------------------------------------------
        //  Rechargement config / force scan
        // ------------------------------------------------------------
        // ⚠️ EnableProcessTrust n'est PAS rechargé à chaud (nécessite un redémarrage)
        // Raison : UntrustedProcessDetector capture _processTrust au constructeur.
        public void ReloadConfig()
        {
            bool oldAutoBlock        = _settings.AutoBlock;
            bool oldMsEnabled        = _settings.MicrosoftIpRangeEnabled;
            int  oldMsRefreshHours   = _settings.MicrosoftIpRangeRefreshHours;
            bool oldGoogleEnabled    = _settings.GoogleIpRangeEnabled;
            int  oldGoogleRefreshHrs = _settings.GoogleIpRangeRefreshHours;
            bool oldAwsEnabled       = _settings.AwsIpRangeEnabled;
            int  oldAwsRefreshHours  = _settings.AwsIpRangeRefreshHours;
            bool oldGeoEnabled       = _settings.GeoIpEnabled;
            string oldGeoProvider    = _settings.GeoIpProvider;
            bool oldReverseDns       = _settings.ReverseDnsEnabled;
            bool oldWinDivert        = _settings.WinDivertEnabled;
            bool oldDigestActif      = _settings.EmailDigestEnabled;
            int  oldDigestMinutes    = _settings.EmailDigestIntervalMinutes;

            _settings.Reload();
            _processTrust?.Reload();

            // ============================================================
            //  1. Patterns scanners (toujours propagés, pas cher)
            // ============================================================
            _trustedScanners?.UpdatePatterns(_settings.ScannerPatterns);

            // Le bilan par e-mail se règle à chaud : sans cette ligne, passer de
            // 120 à 1 minute ne laissait aucune trace dans le journal.
            if (oldDigestActif != _settings.EmailDigestEnabled
                || oldDigestMinutes != _settings.EmailDigestIntervalMinutes)
            {
                CoreLog.Info($"[EMAIL-DIGEST] Réglage changé : bilan " +
                             $"{(_settings.EmailDigestEnabled ? "activé" : "désactivé")}, " +
                             $"intervalle {oldDigestMinutes} → {_settings.EmailDigestIntervalMinutes} min");
            }

            // ============================================================
            //  1 bis. Pilote de capture : coche modifiée depuis l'interface
            // ============================================================
            if (oldWinDivert != _settings.WinDivertEnabled)
            {
                CoreLog.Info($"[CONFIG] WinDivert : {oldWinDivert} → {_settings.WinDivertEnabled}");

                if (!_settings.WinDivertEnabled)
                    SuspendreCapture("configuration");
                else if (_conflitProcessus == null)
                    ReprendreCapture();
            }

            // ============================================================
            //  2. Ranges Microsoft — reconstruire si toggle ou refreshHours changé
            // ============================================================
            if (oldMsEnabled != _settings.MicrosoftIpRangeEnabled
                || oldMsRefreshHours != _settings.MicrosoftIpRangeRefreshHours)
            {
                CoreLog.Info($"[CONFIG] MicrosoftIpRange : ({oldMsEnabled}, {oldMsRefreshHours}h) → " +
                             $"({_settings.MicrosoftIpRangeEnabled}, {_settings.MicrosoftIpRangeRefreshHours}h)");

                _msRanges?.Stop();
                _msRanges = new MicrosoftIpRangeService(
                    _settings.MicrosoftIpRangeEnabled,
                    _settings.MicrosoftIpRangeRefreshHours,
                    _settings.MicrosoftIpRangeUrl);
                _msRanges.Start();

            }

            // ============================================================
            //  2bis. Ranges Amazon — réglages propres
            // ============================================================
            if (oldAwsEnabled != _settings.AwsIpRangeEnabled
                || oldAwsRefreshHours != _settings.AwsIpRangeRefreshHours)
            {
                CoreLog.Info($"[CONFIG] AwsIpRange : ({oldAwsEnabled}, {oldAwsRefreshHours}h) → " +
                             $"({_settings.AwsIpRangeEnabled}, {_settings.AwsIpRangeRefreshHours}h)");

                _awsRanges?.Stop();
                _awsRanges = new AwsIpRangeService(
                    _settings.AwsIpRangeEnabled,
                    _settings.AwsIpRangeRefreshHours,
                    _settings.AwsIpRangeUrl);
                _awsRanges.Start();
            }

            // ============================================================
            //  3. Ranges Google — idem
            // ============================================================
            if (oldGoogleEnabled != _settings.GoogleIpRangeEnabled
                || oldGoogleRefreshHrs != _settings.GoogleIpRangeRefreshHours)
            {
                CoreLog.Info($"[CONFIG] GoogleIpRange : ({oldGoogleEnabled}, {oldGoogleRefreshHrs}h) → " +
                             $"({_settings.GoogleIpRangeEnabled}, {_settings.GoogleIpRangeRefreshHours}h)");

                _googleRanges?.Stop();
                _googleRanges?.Dispose();
                _googleRanges = new GoogleIpRangeService(
                    _settings.GoogleIpRangeEnabled,
                    _settings.GoogleIpRangeRefreshHours);
                _googleRanges.Start();
            }

            // ============================================================
            //  4. Mode AutoBlock — notifier le scheduler email
            // ============================================================
            if (oldAutoBlock != _settings.AutoBlock)
            {
                CoreLog.Info($"[CONFIG] Changement de mode AutoBlock : {oldAutoBlock} → {_settings.AutoBlock}");
                _emailScheduler?.OnModeChanged(oldAutoBlock, _settings.AutoBlock);
            }

            // ============================================================
            //  5. GeoIP — reconstruire si l'un des trois réglages a changé
            // ============================================================
            if (oldGeoEnabled != _settings.GeoIpEnabled
                || !string.Equals(oldGeoProvider, _settings.GeoIpProvider, StringComparison.Ordinal)
                || oldReverseDns != _settings.ReverseDnsEnabled)
            {
                CoreLog.Info($"[CONFIG] GeoIp : activé {oldGeoEnabled} → {_settings.GeoIpEnabled}, " +
                             $"fournisseur « {oldGeoProvider} » → « {_settings.GeoIpProvider} », " +
                             $"reverse DNS {oldReverseDns} → {_settings.ReverseDnsEnabled}");

                // L'ancien objet n'est volontairement pas libéré : des résolutions
                // peuvent être en vol et le champ _geoIp est lu sans verrou. Il est
                // abandonné au ramasse-miettes, ce qui évite une ObjectDisposedException
                // pour un réglage qui ne change qu'à la main et très rarement.
                _geoIp = new GeoIpService(
                    _settings.GeoIpProvider,
                    _settings.GeoIpEnabled,
                    _settings.ReverseDnsEnabled);
            }

            // Protection des ports : la table peut avoir changé, on réapplique.
            _portGuard?.Appliquer();
        }

        public void ForceScan()
        {
            CoreLog.Write("ForceScan demandé (no-op en mode ETW).");
        }

        /// <summary>
        /// Désinstallation : retire toutes les règles pare-feu du produit (blocage
        /// d'IP, blocage de processus, protection des ports, port web) SANS toucher
        /// aux fichiers d'état. Une réinstallation retrouve ainsi ses IP bloquées
        /// (blocked_ips.json → SyncFirewallRules au démarrage) et sa table de ports
        /// (NetMonitor.config → PortGuardService). La protection des ports est arrêtée
        /// et toute resynchronisation bloquée, pour qu'aucune règle ne réapparaisse
        /// avant que le désinstalleur n'arrête le service.
        /// </summary>
        public void LibererPareFou()
        {
            _pareFouLibere = true;

            lock (_pareFusVerrou)
            {
                _pareFusDemande = false;
                _pareFusMinuteur?.Dispose();
                _pareFusMinuteur = null;
            }

            _portGuard?.Dispose();
            _portGuard = null;

            FirewallHelper.ReleaseAllRules();

            CoreLog.Info("[UNINSTALL] Règles pare-feu NetMonitor libérées (fichiers d'état conservés)");
        }

        // ------------------------------------------------------------
        //  Traitement des connexions ETW
        // ------------------------------------------------------------
        private void OnConnectionOpened(object? sender, ConnectionInfo ci)
        {
            _recentConnections.Enqueue(ci);
            while (_recentConnections.Count > MaxRecentConnections)
                _recentConnections.TryDequeue(out _);

            LastUpdateTime = DateTime.Now;

            ci.ProcessName = ProcessResolver.Resolve(ci.Pid);

            foreach (var det in _connDetectors)
            {
                DetectorResult? result = null;
                try { result = det.InspectConnection(ci, _context); }
                catch (Exception ex) { CoreLog.Write($"Détecteur {det.Name} : {ex.Message}"); }

                if (result is { IsThreat: true })
                    RaiseIntrusion(det.Name, result, ci);
            }
        }

        /// <summary>
        /// Voie d'une alerte enregistrée avant l'existence du champ Voie : les
        /// détecteurs de paquets bruts (WinDivert) écrivent « Trafic … » ou
        /// « Réponse … », ceux des connexions (ETW) « Connexion … », « Scan de ports ».
        /// Les étiquettes '[SCANNER CONNU]' ou '[WHITELIST]' en tête sont ignorées.
        /// </summary>
        public static string VoieDepuisMessage(string? message)
        {
            if (string.IsNullOrWhiteSpace(message)) return "";

            string m = message.Trim();

            while (m.StartsWith("["))
            {
                int fin = m.IndexOf(']');
                if (fin < 0) break;
                m = m[(fin + 1)..].TrimStart();
            }

            if (m.StartsWith("Trafic ", StringComparison.OrdinalIgnoreCase)
                || m.StartsWith("Réponse ", StringComparison.OrdinalIgnoreCase)
                || m.StartsWith("Réponse DNS", StringComparison.OrdinalIgnoreCase)
                || m.StartsWith("ICMP Flood", StringComparison.OrdinalIgnoreCase)
                || m.StartsWith("SYN Flood", StringComparison.OrdinalIgnoreCase))
                return "WinDivert";

            if (m.StartsWith("Connexion ", StringComparison.OrdinalIgnoreCase)
                || m.StartsWith("Scan de ports", StringComparison.OrdinalIgnoreCase)
                || m.StartsWith("Comportement de type beaconing", StringComparison.OrdinalIgnoreCase)
                || m.StartsWith("Processus ", StringComparison.OrdinalIgnoreCase))
                return "ETW";

            return "";
        }

        /// <summary>
        /// Niveau IPsum d'une adresse (0 si absente des listes ou liste indisponible).
        /// </summary>
        public int GetIpsumLevel(string? ip)
            => string.IsNullOrWhiteSpace(ip) ? 0 : (_threatIntel?.GetIpsumLevel(ip) ?? 0);

        /// <summary>
        /// Voie de capture de la dernière alerte connue pour une adresse ("" si
        /// aucune alerte). Même logique que la fiche : dernière alerte, sinon
        /// déduction depuis le message pour les alertes antérieures au champ Voie.
        /// </summary>
        public string VoieDe(string? ip)
        {
            if (string.IsNullOrWhiteSpace(ip)) return "";

            var comparaison = StringComparer.OrdinalIgnoreCase;

            lock (_alertsLock)
            {
                var evenements = _alerts.Concat(_auditHistory)
                    .Where(a => comparaison.Equals(a.RemoteIp, ip))
                    .OrderByDescending(a => a.Timestamp)
                    .ToList();

                if (evenements.Count == 0) return "";

                var derniere = evenements[0];
                if (!string.IsNullOrWhiteSpace(derniere.Voie)) return derniere.Voie;

                foreach (var a in evenements)
                {
                    string v = VoieDepuisMessage(a.Message);
                    if (v.Length > 0) return v;
                }
            }

            return "";
        }

        /// <summary>
        /// Toutes les voies de capture qui ont vu une adresse (ETW et/ou WinDivert),
        /// sur l'ensemble de ses alertes (historique + ignorées). ETW en premier.
        /// </summary>
        public List<string> VoiesDe(string? ip)
        {
            var voies = new List<string>();
            if (string.IsNullOrWhiteSpace(ip)) return voies;

            var comparaison = StringComparer.OrdinalIgnoreCase;

            lock (_alertsLock)
            {
                foreach (var a in _alerts.Concat(_auditHistory)
                                        .Where(a => comparaison.Equals(a.RemoteIp, ip)))
                {
                    string v = string.IsNullOrWhiteSpace(a.Voie)
                        ? VoieDepuisMessage(a.Message) : a.Voie;
                    if (v.Length > 0 && !voies.Contains(v, comparaison)) voies.Add(v);
                }

                // La voie du blocage, gardée dans l'entrée bloquée : l'alerte
                // d'origine peut avoir quitté la fenêtre de 500 entrées.
                var bloque = _blockedIps.FirstOrDefault(b =>
                    !b.IsProcess && comparaison.Equals(b.Ip, ip));
                string vBloque = bloque == null ? ""
                    : (string.IsNullOrWhiteSpace(bloque.Voie) ? VoieDepuisMessage(bloque.Message) : bloque.Voie);
                if (vBloque.Length > 0 && !voies.Contains(vBloque, comparaison))
                    voies.Add(vBloque);
            }

            return voies.OrderBy(v => string.Equals(v, "ETW", StringComparison.OrdinalIgnoreCase) ? 0 : 1).ToList();
        }

        private void RaiseIntrusion(string source, DetectorResult r, ConnectionInfo ci)
        {
            // IP déjà bloquée ? enregistre la tentative et ignore l'alerte
            lock (_alertsLock)
            {
                if (!string.IsNullOrWhiteSpace(ci.RemoteIp))
                {
                    var blocked = _blockedIps.FirstOrDefault(b =>
                        !b.IsProcess && string.Equals(b.Ip, ci.RemoteIp, StringComparison.OrdinalIgnoreCase));

                    if (blocked != null)
                    {
                        RegisterBlockedIpRetry(ci.RemoteIp, blocked.Source, blocked.BlockedAt);

                        // Le processus qui a ouvert la connexion peut manquer sur l'alerte
                        // déjà enregistrée (paquet brut vu avant l'ETW) : on la complète.
                        CompleterProcessusAlerte(ci);
                        return;
                    }
                }
            }

            // NOUVEAU : les processus non approuvés vont dans une liste dédiée,
            // SAUF si l'IP distante est whitelistée (Microsoft/Google/Cloudflare).
            // NOTE : on route même si ProcessPath est vide (processus protégés,
            // droits insuffisants, PID recyclé) ? évite qu'ils tombent dans
            // l'historique avec une sévérité Info inutile.
            if (r.IsPendingProcess)
            {
                bool isWhitelisted = !string.IsNullOrWhiteSpace(ci.RemoteIp)
                                  && (FirewallHelper.IsCriticalIp(ci.RemoteIp)
                                      || _msRanges?.IsMicrosoftIp(ci.RemoteIp) == true);

                if (!isWhitelisted)
                {
                    AddOrUpdatePendingProcess(r, ci);
                    return;
                }
                // Sinon : on laisse tomber vers AddIntrusion qui va détecter le
                // whitelist et mettre l'alerte dans _auditHistory.
            }

            var evt = new IntrusionEvent
            {
                Timestamp   = ci.Timestamp,
                Source      = source,
                Severity    = r.Severity,
                Message     = r.Message,
                RemoteIp    = ci.RemoteIp,
                RemotePort  = ci.RemotePort,
                LocalPort   = ci.LocalPort,
                Pid         = ci.Pid,
                ProcessName = ci.ProcessName,
                ProcessPath = r.ProcessPath,
                TrustReason = r.TrustReason,               
                Details     = r.Details,
                IsOutbound  = ci.IsOutbound, 
                Voie        = "ETW",
            };

            AddIntrusion(evt);
        }

        /// <summary>
        /// Complète avec le processus d'une connexion ETW les alertes de la même IP
        /// qui ne le portent pas encore — quand le paquet brut a été vu avant la
        /// connexion, l'alerte dit « Network Packet » et le processus manque.
        /// </summary>
        private void CompleterProcessusAlerte(ConnectionInfo ci)
        {
            if (string.IsNullOrWhiteSpace(ci.RemoteIp) || ci.Pid <= 0) return;

            bool modifie = false;
            string? chemin = null;

            lock (_alertsLock)
            {
                foreach (var a in _alerts.Concat(_activeIntrusions))
                {
                    if (!string.Equals(a.RemoteIp, ci.RemoteIp, StringComparison.OrdinalIgnoreCase)) continue;
                    if (a.Pid > 0) continue;

                    chemin ??= ProcessResolver.ResolvePath(ci.Pid);

                    a.Pid         = ci.Pid;
                    a.ProcessName = ci.ProcessName;
                    if (string.IsNullOrWhiteSpace(a.ProcessPath)) a.ProcessPath = chemin;
                    modifie = true;
                }
            }

            if (modifie) SaveHistory();
        }

        /// <summary>
        /// Complète avec un processus (PID trouvé dans la table des sockets) les
        /// alertes de cette IP qui n'en portent pas encore — « Network Packet ».
        /// </summary>
        private void CompleterProcessusAlerte(string ip, int pid)
        {
            if (string.IsNullOrWhiteSpace(ip) || pid <= 0) return;

            string? nom = ProcessResolver.Resolve(pid);
            string? chemin = ProcessResolver.ResolvePath(pid);

            bool modifie = false;

            lock (_alertsLock)
            {
                foreach (var a in _alerts.Concat(_activeIntrusions))
                {
                    if (!string.Equals(a.RemoteIp, ip, StringComparison.OrdinalIgnoreCase)) continue;
                    if (a.Pid > 0) continue;

                    a.Pid         = pid;
                    a.ProcessName = nom;
                    if (string.IsNullOrWhiteSpace(a.ProcessPath)) a.ProcessPath = chemin;
                    modifie = true;
                }
            }

            if (modifie)
            {
                SaveHistory();
                CoreLog.Info($"[PROCESS] {ip} : processus complété ({nom}, PID {pid})");
            }
        }

        private void AddOrUpdatePendingProcess(DetectorResult r, ConnectionInfo ci)
        {
            // ✅ Filtre les processus système légitimes (PID noyau, noms connus,
            //    chemins Microsoft avec signature valide) → jamais dans le tableau 1bis
            if (SystemProcessFilter.ShouldIgnore(ci.Pid, ci.ProcessName, r.ProcessPath))
            {
                CoreLog.Debug($"[PENDING] Ignoré (processus système) : PID={ci.Pid} name={ci.ProcessName} path={r.ProcessPath}");
                return;
            }

            // Fallback si le chemin n'a pas pu être résolu (processus protégé, PID recyclé…)
            string pathKey = string.IsNullOrWhiteSpace(r.ProcessPath)
                ? $"[no-path]::{ci.ProcessName ?? "?"}"
                : r.ProcessPath;
            string displayPath = string.IsNullOrWhiteSpace(r.ProcessPath)
                ? $"(chemin inaccessible — PID {ci.Pid})"
                : r.ProcessPath;
            string reason = string.IsNullOrWhiteSpace(r.ProcessPath)
                ? "chemin inaccessible (droits insuffisants ou processus protégé)"
                : (r.TrustReason ?? "");

            lock (_pendingLock)
            {
                var existing = _pendingProcesses.FirstOrDefault(p =>
                    string.Equals(p.ProcessPath, pathKey, StringComparison.OrdinalIgnoreCase));

                if (existing == null)
                {
                    _pendingProcesses.Add(new PendingProcessInfo
                    {
                        ProcessPath = pathKey,
                        ProcessName = ci.ProcessName ?? "?",
                        TrustReason = reason,
                        RemoteIp = ci.RemoteIp,
                        RemotePort = ci.RemotePort,
                        Pid = ci.Pid,
                        FirstSeen = DateTime.UtcNow,
                        LastSeen = DateTime.UtcNow,
                        Count = 1,
                        Severity = r.Severity,
                        Detector = "UntrustedProcess"
                    });

                    CoreLog.Info($"[PENDING] Nouveau processus à examiner : {ci.ProcessName} ({displayPath})");
                }
                else
                {
                    existing.LastSeen = DateTime.UtcNow;
                    existing.Count++;
                    existing.Pid = ci.Pid;
                    existing.RemoteIp = ci.RemoteIp;
                    existing.RemotePort = ci.RemotePort;
                    if (r.Severity > existing.Severity)
                        existing.Severity = r.Severity;
                }

                if (_pendingProcesses.Count > 200)
                    _pendingProcesses.RemoveAt(0);
            }
        }

        /// <summary>
        /// État du service de géolocalisation, pour l indicateur de la barre d état :
        /// actif, quota épuisé (et jusqu à quand), nombre d IP en cache.
        /// </summary>
        public (bool Actif, bool QuotaEpuise, DateTime Reprise, int EnCache) GetGeoIpStatus()
        {
            if (_geoIp == null) return (false, false, DateTime.MinValue, 0);

            return (_geoIp.IsEnabled,
                    _geoIp.IsQuotaExceeded,
                    _geoIp.QuotaResumeAt,
                    _geoIp.CacheCount);
        }

        public List<PendingProcessInfo> GetPendingProcesses()
        {
            lock (_pendingLock) return _pendingProcesses.ToList();
        }

        public bool WhitelistProcess(string processPath)
        {
            if (string.IsNullOrWhiteSpace(processPath)) return false;
            if (_processTrust == null) return false;

            // Un processus dont le chemin n'a pas pu être lu n'a pas d'entrée
            // utilisable : la clé « [no-path]::Nom » ne correspondra jamais au
            // chemin réel, et le processus reviendrait indéfiniment dans la liste.
            if (processPath.StartsWith("[no-path]::", StringComparison.OrdinalIgnoreCase))
            {
                CoreLog.Warn($"Approbation refusée : chemin inconnu pour {processPath[11..]} — relancez la détection quand le processus tourne");
                return false;
            }

            // Cherche le processus en attente pour récupérer son nom
            PendingProcessInfo? pending;
            lock (_pendingLock)
            {
                pending = _pendingProcesses.FirstOrDefault(p =>
                    string.Equals(p.ProcessPath, processPath, StringComparison.OrdinalIgnoreCase));
            }

            if (pending == null) return false;

            var entry = new ProcessTrustInfo
            {
                Name = pending.ProcessName,
                Path = pending.ProcessPath,
                Enabled = true
            };

            if (!_processTrust.AddToWhitelist(entry)) return false;

            lock (_pendingLock)
            {
                _pendingProcesses.RemoveAll(p =>
                    string.Equals(p.ProcessPath, processPath, StringComparison.OrdinalIgnoreCase));
            }

            // Trace dans l'audit
            lock (_alertsLock)
            {
                _auditHistory.Add(new IntrusionEvent
                {
                    Timestamp   = DateTime.UtcNow,
                    Source      = "UntrustedProcess",
                    Severity    = Severity.Info,
                    Message     = $"[WHITELIST MANUELLE] {pending.ProcessName} ajouté à la liste blanche",
                    RemoteIp    = pending.RemoteIp,
                    RemotePort  = pending.RemotePort,
                    Pid         = pending.Pid,
                    ProcessName = pending.ProcessName,
                    ProcessPath = pending.ProcessPath,
                    TrustReason = "Ajouté à la liste blanche manuellement",
                    Details     = processPath
                });
                if (_auditHistory.Count > 500) _auditHistory.RemoveAt(0);
            }
            SaveAudit();

            CoreLog.Info($"Processus whitelisté : {pending.ProcessName} ({processPath})");
            return true;
        }

        /// <summary>
        /// Autorise un processus par son seul chemin : ni empreinte ni signature ne
        /// sont comparées, donc une recompilation ne le ramène plus dans la liste des
        /// examens. C'est un choix assumé — ce processus ne sera plus contrôlé.
        /// </summary>
        public bool AutoriserProcessusParChemin(string processPath)
        {
            if (string.IsNullOrWhiteSpace(processPath)) return false;
            if (_processTrust == null) return false;

            if (processPath.StartsWith("[no-path]::", StringComparison.OrdinalIgnoreCase))
            {
                CoreLog.Warn($"Autorisation refusée : chemin inconnu pour {processPath[11..]}");
                return false;
            }

            PendingProcessInfo? pending;
            lock (_pendingLock)
            {
                pending = _pendingProcesses.FirstOrDefault(p =>
                    string.Equals(p.ProcessPath, processPath, StringComparison.OrdinalIgnoreCase));
            }

            if (pending == null) return false;

            var entry = new ProcessTrustInfo
            {
                Name               = pending.ProcessName,
                Path               = pending.ProcessPath,
                ConfianceParChemin = true,
                Enabled            = true
            };

            if (!_processTrust.AddToWhitelist(entry)) return false;

            lock (_pendingLock)
            {
                _pendingProcesses.RemoveAll(p =>
                    string.Equals(p.ProcessPath, processPath, StringComparison.OrdinalIgnoreCase));
            }

            // Trace dans l'audit : une autorisation sans contrôle doit rester visible.
            lock (_alertsLock)
            {
                _auditHistory.Add(new IntrusionEvent
                {
                    Timestamp   = DateTime.UtcNow,
                    Source      = "UntrustedProcess",
                    Severity    = Severity.Info,
                    Message     = $"[AUTORISÉ PAR CHEMIN] {pending.ProcessName} ne sera plus contrôlé",
                    RemoteIp    = pending.RemoteIp,
                    RemotePort  = pending.RemotePort,
                    Pid         = pending.Pid,
                    ProcessName = pending.ProcessName,
                    ProcessPath = pending.ProcessPath,
                    TrustReason = "Autorisé par chemin — ni empreinte ni signature",
                    Details     = processPath
                });
                if (_auditHistory.Count > 500) _auditHistory.RemoveAt(0);
            }
            SaveAudit();

            CoreLog.Warn($"Processus autorisé par chemin : {pending.ProcessName} ({processPath})");
            return true;
        }

        public bool BlockProcess(string processPath, out string errorMessage)
        {
            errorMessage = "";
            if (string.IsNullOrWhiteSpace(processPath))
            {
                errorMessage = "Chemin vide.";
                return false;
            }

            if (!FirewallHelper.BlockProcess(processPath, out errorMessage))
                return false;

            PendingProcessInfo? pending;
            lock (_pendingLock)
            {
                pending = _pendingProcesses.FirstOrDefault(p =>
                    string.Equals(p.ProcessPath, processPath, StringComparison.OrdinalIgnoreCase));
            }

            if (pending != null)
            {
                lock (_alertsLock)
                {
                    // Un même processus peut être bloqué plusieurs fois (il réapparaît après
                    // le blocage). On met à jour l'entrée existante au lieu d'en ajouter une
                    // seconde : sinon la liste contient des doublons et les dictionnaires
                    // indexés par nom de processus (affichage web, IPC) lèvent
                    // « An item with the same key has already been added ».
                    var existing = _blockedIps.FirstOrDefault(b =>
                        b.IsProcess &&
                        string.Equals(b.ProcessPath, pending.ProcessPath, StringComparison.OrdinalIgnoreCase));

                    if (existing != null)
                    {
                        existing.BlockedAt = DateTime.UtcNow;
                        existing.Severity  = pending.Severity.ToString();
                        existing.Message   = pending.TrustReason ?? existing.Message;
                    }
                    else
                    {
                        _blockedIps.Add(new BlockedIpInfo
                        {
                            Ip              = pending.ProcessName,         // nom court pour l'affichage
                            ProcessPath     = pending.ProcessPath,
                            IsProcess       = true,
                            BlockedAt       = DateTime.UtcNow,
                            Source          = "UntrustedProcess",
                            Message         = pending.TrustReason ?? "Processus bloqué",
                            Details         = pending.ProcessPath,
                            Severity        = pending.Severity.ToString(),   // ← restauré (comme avant)
                            Origin          = pending.Origin
                        });
                    }
                }

                lock (_pendingLock)
                {
                    _pendingProcesses.RemoveAll(p =>
                        string.Equals(p.ProcessPath, processPath, StringComparison.OrdinalIgnoreCase));
                }

                SaveBlockedIps();
                CoreLog.Info($"Processus bloqué : {pending.ProcessName} ({processPath})");
            }

            return true;
        }

        /// <summary>
        /// Retire un processus de la liste d'attente sans le whitelister ni le bloquer.
        /// Utile pour les faux positifs qu'on ne veut plus voir.
        /// </summary>
        public bool DismissPendingProcess(string processPathOrKey)
        {
            if (string.IsNullOrWhiteSpace(processPathOrKey)) return false;

            lock (_pendingLock)
            {
                // On cherche par chemin exact (qui peut être un chemin classique ou "[no-path]::Nom")
                int removed = _pendingProcesses.RemoveAll(p =>
                    string.Equals(p.ProcessPath, processPathOrKey, StringComparison.OrdinalIgnoreCase));

                if (removed > 0)
                {
                    CoreLog.Info($"[PENDING] Processus retiré manuellement de la liste : {processPathOrKey}");
                    return true;
                }
            }

            return false;
        }

        public bool UnblockProcess(string processPath)
        {
            if (string.IsNullOrWhiteSpace(processPath)) return false;

            FirewallHelper.UnblockProcess(processPath);

            bool removed = false;
            lock (_alertsLock)
            {
                removed = _blockedIps.RemoveAll(b => b.IsProcess &&
                    string.Equals(b.ProcessPath, processPath, StringComparison.OrdinalIgnoreCase)) > 0;
            }

            if (removed) SaveBlockedIps();
            return removed;
        }

        public List<ProcessTrustInfo> GetWhitelistEntries()
        {
            return _processTrust?.GetAll() ?? new List<ProcessTrustInfo>();
        }

        public bool RemoveWhitelistEntry(string path)
        {
            return _processTrust?.RemoveFromWhitelist(path) ?? false;
        }

        public bool SetWhitelistEntryEnabled(string path, bool enabled)
        {
            return _processTrust?.SetEnabled(path, enabled) ?? false;
        }

        // ------------------------------------------------------------
        //  Traitement des paquets bruts (WinDivert)
        // ------------------------------------------------------------
        private void RaiseIntrusionPacket(string source, DetectorResult r, NetworkEvent evt)
        {
            // Détermine qui est "remote" et qui est "local" selon le sens du paquet
            string remoteIp   = evt.IsOutbound ? evt.DestIp   : evt.SourceIp;
            int    remotePort = evt.IsOutbound ? evt.DestPort : evt.SourcePort;
            int    localPort  = evt.IsOutbound ? evt.SourcePort : evt.DestPort;

            // IP distante déjà bloquée ? enregistre la tentative et ignore
            bool dejaBloquee = false;
            lock (_alertsLock)
            {
                if (!string.IsNullOrWhiteSpace(remoteIp))
                {
                    var blocked = _blockedIps.FirstOrDefault(b =>
                        !b.IsProcess && string.Equals(b.Ip, remoteIp, StringComparison.OrdinalIgnoreCase));

                    if (blocked != null)
                    {
                        RegisterBlockedIpRetry(remoteIp, blocked.Source, blocked.BlockedAt);
                        dejaBloquee = true;
                    }
                }
            }

            if (dejaBloquee)
            {
                // Les paquets suivants ne créent plus d'alerte (compteur de tentatives) :
                // pour une sortie, on complète quand même le processus sur l'alerte déjà
                // enregistrée si elle ne le porte pas — au plus une lecture de la table
                // des sockets toutes les 5 s par IP.
                if (evt.IsOutbound
                    && (!_dernierEssaiProcessus.TryGetValue(remoteIp, out var essai)
                        || (DateTime.UtcNow - essai).TotalSeconds >= 5))
                {
                    _dernierEssaiProcessus[remoteIp] = DateTime.UtcNow;

                    int pidRetry = SocketOwner.TrouverPid(evt.Protocol, evt.SourceIp, localPort, remoteIp, remotePort);
                    if (pidRetry > 0) CompleterProcessusAlerte(remoteIp, pidRetry);
                }

                return;
            }

            // Le paquet brut ne porte pas de processus. Pour une sortie, la table des
            // sockets de Windows dit qui possède la connexion — le processus qui a
            // initié la connexion, ou le service qui répond sur son port d'écoute.
            int pid = 0;
            string? nomProcessus = null;
            string? cheminProcessus = null;

            if (evt.IsOutbound)
            {
                pid = SocketOwner.TrouverPid(evt.Protocol, evt.SourceIp, localPort, remoteIp, remotePort);

                if (pid > 0)
                {
                    nomProcessus    = ProcessResolver.Resolve(pid);
                    cheminProcessus = ProcessResolver.ResolvePath(pid);
                }
            }

            var intrusion = new IntrusionEvent
            {
                Timestamp = evt.Timestamp,
                Source = source,
                Severity = r.Severity,
                Message = r.Message,
                RemoteIp = remoteIp,
                RemotePort = remotePort,
                LocalPort = localPort,
                Pid = pid,
                ProcessName = nomProcessus ?? "Network Packet",
                ProcessPath = cheminProcessus,
                Details = r.Details,
                IsOutbound = evt.IsOutbound,
                EstReponse = r.EstReponse,
                Voie = "WinDivert"
            };

            AddIntrusion(intrusion);
        }

        // ------------------------------------------------------------
        //  Méthode commune d'ajout d'alerte
        // ------------------------------------------------------------
        private void AddIntrusion(IntrusionEvent evt)
        {
            // ============================================================
            //  Évaluation de la sévérité via SeverityScorer (D5)
            // ============================================================
            var giForSeverity = string.IsNullOrWhiteSpace(evt.RemoteIp)
                ? null
                : _geoIp?.TryGetCached(evt.RemoteIp);
            evt.Severity = SeverityScorer.Evaluate(
                evt.RemoteIp,
                giForSeverity?.ReverseDns,
                giForSeverity?.Isp,
                giForSeverity?.Org,
                evt.Source,
                evt.Severity,
                _settings,
                _googleRanges,
                _msRanges,         
                _threatIntel,    
                out var origin);  
            evt.Origin = origin;  

            // Marquer les scanners connus (sans les ignorer)
            if (_trustedScanners != null && !string.IsNullOrWhiteSpace(evt.RemoteIp))
            {
                var known = _trustedScanners.TryGetCached(evt.RemoteIp);
                if (known == true)
                {
                    evt.IsKnownScanner = true;
                    // Ne pas écraser une raison déjà posée : « IP Microsoft vérifiée
                    // (liste officielle) » en dit plus que « scanner de recherche »,
                    // et c'est elle qu'on relit en cas de doute.
                    if (string.IsNullOrWhiteSpace(evt.TrustReason))
                        evt.TrustReason = "Scanner de recherche légitime (bloqué en mode strict)";
                }
                else if (!known.HasValue)
                {
                    _trustedScanners.CheckInBackground(evt.RemoteIp);
                }
            }

            // --- 1. Détection des scanners de recherche légitimes ---
            if (_trustedScanners != null && !string.IsNullOrWhiteSpace(evt.RemoteIp))
            {
                // ⚠ NE PAS écraser une sévérité déjà décidée. Bot et Crawler ont leur
                // propre sens ; Safe et Whitelisted viennent d'une liste de confiance.
                // Les rétrograder en Trusted effaçait justement l'information qui
                // empêche le blocage : une IP de la liste Microsoft officielle se
                // retrouvait « scanner connu », puis bloquée par le pare-feu.
                if (evt.Severity == Severity.Bot || evt.Severity == Severity.Crawler
                    || evt.Severity == Severity.Safe || evt.Severity == Severity.Whitelisted)
                {
                    CoreLog.Debug($"[SCANNER] {evt.RemoteIp} → {evt.Severity} conservé (sévérité déjà décidée)");
                }
                else
                {
                    var known = _trustedScanners.TryGetCached(evt.RemoteIp);

                    if (known != true && giForSeverity != null)
                    {
                        bool isOrgMatch = PatternMatcher.MatchesAny(
                                              new[] { giForSeverity.Org, giForSeverity.Isp },
                                              _settings.ScannerPatterns, accepterNomDeFournisseur: true);
                        if (isOrgMatch) known = true;
                    }

                    if (known == true)
                    {
                        evt.IsKnownScanner = true;
                        evt.Severity = Severity.Trusted;   // ← Modifié
                        evt.Message = $"[SCANNER CONNU] {evt.Message}";
                        evt.TrustReason = "Scanner de recherche légitime (bloqué en mode strict)";
                    }
                    else if (!known.HasValue)
                    {
                        _trustedScanners.CheckInBackground(evt.RemoteIp);
                    }
                }
            }

            // --- 2a. Override manuel "Safe ?" ---
            if (!string.IsNullOrWhiteSpace(evt.RemoteIp) && _manualSafeIps.ContainsKey(evt.RemoteIp))
            {
                evt.Severity = Severity.Safe;
                evt.Message = $"[WHITELIST] {evt.Message}";
                evt.TrustReason = "Marqué Safe manuellement";

                lock (_alertsLock)
                {
                    _auditHistory.Add(evt);
                    if (_auditHistory.Count > 500) _auditHistory.RemoveAt(0);
                }
                SaveAudit();

                _geoIp?.ResolveInBackground(evt.RemoteIp);
                CoreLog.Debug($"[SAFE?] {evt.RemoteIp} → Safe (override manuel)");
                return;
            }

            // --- 2b. Cas "Microsoft-like" — vérifier dans le JSON officiel ---
            bool isMSLike = !string.IsNullOrWhiteSpace(evt.RemoteIp) && FirewallHelper.IsMicrosoftLike(evt.RemoteIp);

            if (isMSLike)
            {
                bool inJson = _msRanges?.IsMicrosoftIp(evt.RemoteIp!) == true;

                if (inJson)
                {
                    // ✓ Vraie IP Microsoft : le trafic passe, et l'affaire est classée.
                    evt.Severity = Severity.Safe;
                    evt.Message = $"[WHITELIST] {evt.Message}";
                    evt.TrustReason = "IP Microsoft vérifiée (liste officielle)";
                    evt.TrustedList = "Microsoft";

                    lock (_alertsLock)
                    {
                        _auditHistory.Add(evt);
                        if (_auditHistory.Count > 500) _auditHistory.RemoveAt(0);
                    }
                    SaveAudit();

                    _geoIp?.ResolveInBackground(evt.RemoteIp!);
                    CoreLog.Debug($"[MS-VERIFIED] {evt.RemoteIp} → Safe (liste officielle)");
                    return;
                }
                else if (_awsRanges?.IsAwsIp(evt.RemoteIp!) == true)
                {
                    // La plage ressemble à Microsoft, mais elle appartient à Amazon.
                    // Ce n est donc pas une anomalie : on ne marque rien ici, et les
                    // détecteurs suivants (scanner, bot, réputation) jugent normalement.
                    CoreLog.Debug($"[AWS] {evt.RemoteIp} : plage Microsoft-like appartenant à Amazon");
                }
                else
                {
                    // ✗ Ressemble à Microsoft mais absente de la liste officielle :
                    // c'est précisément le cas douteux. Critique et rouge, donc visible,
                    // mais en attente d'examen — jamais bloquée automatiquement, car
                    // elle peut très bien être un service Microsoft non tagué.
                    evt.Severity = Severity.Critical;
                    evt.Message = $"[À VÉRIFIER] {evt.Message}";
                    evt.TrustReason = "Ressemble à Microsoft mais absente de la liste officielle";
                    evt.TrustedList = "Microsoft ?";

                    CoreLog.Warn($"[MS-SUSPECT] {evt.RemoteIp} → Critical, à vérifier " +
                                 $"(JSON: {(_msRanges?.IsLoaded == true ? "chargé" : "non chargé")})");
                    // ↓ Continue vers les intrusions actives
                }
            }
            // --- 2c. IP critiques restantes (Cloudflare, réseau local) ---
            // Google n'est plus ici : ses plages ont leur propre liste, et ses adresses
            // doivent pouvoir être bloquées. Elles sont classées par SeverityScorer —
            // Bot pour un robot officiel, Critical sinon — puis suivent le chemin
            // commun, ce qui rend enfin le drapeau Bot visible et blocable.
            else if (!string.IsNullOrWhiteSpace(evt.RemoteIp) && FirewallHelper.IsCriticalIp(evt.RemoteIp))
            {
                evt.Severity = Severity.Safe;
                evt.Message = $"[WHITELIST] {evt.Message}";
                evt.TrustReason = "IP de confiance (Cloudflare / réseau local)";

                lock (_alertsLock)
                {
                    _auditHistory.Add(evt);
                    if (_auditHistory.Count > 500) _auditHistory.RemoveAt(0);
                }
                SaveAudit();

                _geoIp?.ResolveInBackground(evt.RemoteIp);
                CoreLog.Debug($"[FILTRÉ] {evt.RemoteIp} → Safe (IP critique de confiance)");
                return;
            }

            // --- 2d. Verdict de confiance : Safe ou Whitelisted ---
            // Le calculateur peut blanchir sans passer par les chemins ci-dessus : une
            // IP de la liste Microsoft dont les préfixes ne sont pas « Microsoft-like »
            // (4.150.x, par exemple), une plage Cloudflare, le réseau local, un motif de
            // confiance. Ces alertes n'ont rien à faire dans les intrusions actives :
            // elles y restaient jusqu'au redémarrage suivant, et gonflaient le bilan
            // périodique d'alertes qui n'en étaient pas. Elles rejoignent les ignorées.
            if (evt.Severity == Severity.Safe || evt.Severity == Severity.Whitelisted)
            {
                if (string.IsNullOrWhiteSpace(evt.TrustReason))
                    evt.TrustReason = evt.Severity == Severity.Safe
                        ? "Sévérité Safe : aucune action"
                        : "Liste blanche de l'utilisateur";

                lock (_alertsLock)
                {
                    _auditHistory.Add(evt);
                    if (_auditHistory.Count > 500) _auditHistory.RemoveAt(0);
                }
                SaveAudit();

                if (!string.IsNullOrWhiteSpace(evt.RemoteIp))
                    _geoIp?.ResolveInBackground(evt.RemoteIp);

                CoreLog.Debug($"[FILTRÉ] {evt.RemoteIp} → {evt.Severity} (verdict de confiance, vers les ignorées)");
                return;
            }

            // --- 3. BLOCAGE AUTOMATIQUE (si activé) ---
            // Lu avant la tentative : le premier événement d'une IP refusée doit
            // tout de même être enregistré, seule la suite est mise en sourdine.
            bool refusRecent = BlocageRefuseRecemment(evt.RemoteIp);

            if (_settings.AutoBlock && !string.IsNullOrWhiteSpace(evt.RemoteIp))
            {
                bool shouldBlock = false;

                if (evt.IsKnownScanner)
                {
                    shouldBlock = _settings.BlockKnownScanners;
                }
                else if (evt.Severity == Severity.Critical || evt.Severity == Severity.High)
                {
                    shouldBlock = _settings.AutoBlockCritical;
                }
                else if (evt.Severity == Severity.Warning || evt.Severity == Severity.Info)
                {
                    shouldBlock = _settings.AutoBlockWarning;
                }
                else if (evt.Severity == Severity.Bot)
                {
                    shouldBlock = _settings.BlockBots;        
                }
                else if (evt.Severity == Severity.Crawler)
                {
                    shouldBlock = _settings.BlockCrawlers;    
                }
                // On ne bloque jamais Safe, Whitelisted, ToCheck.

                // Une IP Microsoft authentifiée garde sa sévérité mais n'est jamais
                // bloquée : la couper emporterait Windows Update, Teams, OneDrive.
                // Une IP qui ressemble à Microsoft sans figurer dans la liste officielle
                // reste à vérifier : on la signale, mais on ne la bloque pas — ce peut
                // être un service Microsoft non tagué.
                //
                // L'appartenance à la liste officielle se lit dans la liste elle-même,
                // et non dans TrustedList : celui-ci n'est renseigné que par un seul
                // chemin, et la vérification « scanner connu » écrase la sévérité sans
                // le remplir. C'est par là qu'une IP Microsoft a été bloquée alors que
                // le calculateur l'avait classée Safe.
                bool microsoftVerifiee = _msRanges?.IsMicrosoftIp(evt.RemoteIp!) == true;

                bool microsoftProbable = microsoftVerifiee
                    || (evt.TrustedList ?? "").StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase);

                // Et comme pour un blocage refusé, on ne répète pas l'alerte à chaque
                // paquet : le premier événement est signalé, les suivants se taisent
                // pendant le délai de grâce.
                if (microsoftProbable && !string.IsNullOrWhiteSpace(evt.RemoteIp))
                    _refusBlocage[evt.RemoteIp] = DateTime.UtcNow;

                // Rien ne sert de bloquer une IP dont on ignore encore l'identité. Le
                // calculateur a classé sur la seule liste noire, faute de savoir à qui
                // l'adresse appartient : c'est ainsi qu'un scanner de recherche
                // whitelisté a été bloqué. On reporte donc la décision le temps du
                // premier regard — mais on la programme, on ne l'espère pas : une IP qui
                // frappe six fois en une seconde puis se tait ne reviendra jamais.
                bool identiteInconnue = giForSeverity == null;
                bool reportActif = false;

                if (identiteInconnue && !string.IsNullOrWhiteSpace(evt.RemoteIp))
                {
                    if (_blocageReporte.TryGetValue(evt.RemoteIp, out var enAttente))
                    {
                        reportActif = (DateTime.UtcNow - enAttente.Quand).TotalSeconds < EnrichissementDelaiSeconds;
                        if (!reportActif) _blocageReporte.TryRemove(evt.RemoteIp, out _);
                    }
                    else if (shouldBlock)
                    {
                        _blocageReporte[evt.RemoteIp] = (evt, DateTime.UtcNow);
                        reportActif = true;
                        _geoIp?.ResolveInBackground(evt.RemoteIp);
                        PlanifierDecisionReportee(evt.RemoteIp);
                        CoreLog.Debug($"[AUTO-BLOCK] {evt.RemoteIp} : décision reportée de {EnrichissementDelaiSeconds}s, identité encore inconnue");
                    }
                }

                if (shouldBlock && !refusRecent && !microsoftProbable && !reportActif)
                {
                    if (BlockIp(evt.RemoteIp, out string fwError,
                                evt.Source, evt.Message, evt.Details, evt.Severity.ToString(),
                                isAutomatic: true, origin: evt.Origin,
                                isOutbound: evt.IsOutbound,
                                voie: string.IsNullOrWhiteSpace(evt.Voie) ? VoieDepuisMessage(evt.Message) : evt.Voie))
                    {
                        CoreLog.Write($"[AUTO-BLOCK] IP {evt.RemoteIp} bloquée automatiquement " +
                                      $"(détecteur: {evt.Source}, sévérité: {evt.Severity})");

                        _autoBlockedTempIps[evt.RemoteIp!] = DateTime.UtcNow.AddSeconds(AutoBlockVisibilitySeconds);
                    }
                    else
                    {
                        // Blocage impossible — plage critique le plus souvent. On le note
                        // une fois, puis on se tait pendant le délai de grâce.
                        _refusBlocage[evt.RemoteIp!] = DateTime.UtcNow;
                        CoreLog.Warn($"[AUTO-BLOCK] Échec du blocage de {evt.RemoteIp} : {fwError}");
                    }
                }
            }

            // Un scan en cours produit plusieurs paquets par seconde pour la même IP.
            // Pendant le délai de grâce, on n'enregistre plus rien : l'alerte initiale
            // suffit, et le journal reste lisible.
            if (refusRecent) return;

            // --- 4. Traitement normal (UNE SEULE FOIS) ---
            bool isNewAlert = false;

            lock (_alertsLock)
            {
                _alerts.Add(evt);
                if (_alerts.Count > 500) _alerts.RemoveAt(0);

                _activeIntrusions.Add(evt);
                if (_activeIntrusions.Count > 200) _activeIntrusions.RemoveAt(0);

                var limit = DateTime.UtcNow.AddMinutes(-60);
                var recentDuplicates = _alerts.Where(a =>
                    a.RemoteIp == evt.RemoteIp &&
                    a.Source == evt.Source &&
                    a.Timestamp >= limit).ToList();

                if (recentDuplicates.Count == 1) isNewAlert = true;
            }

            CoreLog.Write($"[ALERT] {evt.Severity} | {evt.Source} | {evt.Message}");
            SaveHistory();

            // --- 5. Enqueue email ---
            if (isNewAlert &&
                (evt.Severity == Severity.Warning ||
                 evt.Severity == Severity.High ||
                 evt.Severity == Severity.Critical))
            {
                _emailScheduler?.Enqueue(evt);
            }
        }

        // ============================================================
        //  Problèmes persistants exposés à l'UI (popup, journal…)
        // ============================================================
        private readonly ConcurrentDictionary<string, ProblemItem> _persistentProblems = new();

        public void ReportProblem(string category, string message, string severity = "critical")
        {
            // Clé stable : même problème => même clé => pas de doublon
            string id = $"{category}:{message}";
            _persistentProblems[id] = new ProblemItem
            {
                Timestamp = DateTime.UtcNow,
                Severity  = severity,
                Category  = category,
                Message   = message
            };
            CoreLog.Warn($"[PROBLEM] {category} : {message}");
        }

        public List<ProblemItem> GetPersistentProblems()
        {
            return _persistentProblems.Values
                .OrderByDescending(p => p.Timestamp)
                .ToList();
        }

        public void ClearPersistentProblems()
        {
            _persistentProblems.Clear();
        }
        
        public void LoadAudit()
        {
            try
            {
                if (!File.Exists(AuditFile))
                {
                    SaveAudit();
                    return;
                }
                var json = File.ReadAllText(AuditFile);
                var list = System.Text.Json.JsonSerializer.Deserialize<List<IntrusionEvent>>(json, JsonFileOpts);
                if (list != null)
                {
                    // Traces PortGuard fausses de l'ancienne version : WinDivert voit le SYN
                    // avant que le pare-feu ne le jette, et le traçait « Connexion autorisée »
                    // même pour une IP bloquée (la ligne n'a alors pas « (autorisé : …) »).
                    // On les retire ici, une fois pour toutes.
                    int faussesTraces = list.RemoveAll(e =>
                        string.Equals(e.Source, "PortGuard", StringComparison.OrdinalIgnoreCase)
                        && !(e.Message ?? "").Contains("(autorisé :", StringComparison.Ordinal));

                    if (faussesTraces > 0)
                        CoreLog.Info($"[AUDIT] {faussesTraces} trace(s) PortGuard fausse(s) retirée(s)");

                    // Les entrées antérieures aux origines Cloudflare et Local portent
                    // Unknown alors que l'information est dans leur raison. On les
                    // reclasse ici : sans cela, l'historique afficherait éternellement
                    // « Inconnu » sur des IP dont on sait pertinemment d'où elles viennent.
                    int reclassees = 0;

                    foreach (var evt in list)
                    {
                        if (evt.Origin != IpOrigin.Unknown) continue;
                        if (string.IsNullOrWhiteSpace(evt.RemoteIp)) continue;

                        if (FirewallHelper.IsCloudflareIp(evt.RemoteIp))      { evt.Origin = IpOrigin.Cloudflare; reclassees++; }
                        else if (FirewallHelper.IsLocalIp(evt.RemoteIp))      { evt.Origin = IpOrigin.Local;      reclassees++; }
                        else if (FirewallHelper.IsGoogleIp(evt.RemoteIp))     { evt.Origin = IpOrigin.Bot;        reclassees++; }
                    }

                    lock (_alertsLock)
                    {
                        _auditHistory.Clear();
                        _auditHistory.AddRange(list);
                    }

                    if (reclassees > 0 || faussesTraces > 0)
                    {
                        if (reclassees > 0)
                            CoreLog.Info($"[AUDIT] {reclassees} origine(s) précisée(s) (Cloudflare / local / Google)");
                        SaveAudit();
                    }
                }
            }
            catch (Exception ex) { CoreLog.Warn($"LoadAudit : {ex.Message}"); }
        }

        private void SaveAudit()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(AuditFile)!);
                List<IntrusionEvent> snapshot;
                lock (_alertsLock) snapshot = _auditHistory.ToList();

                var json = System.Text.Json.JsonSerializer.Serialize(snapshot, JsonFileOpts);
                File.WriteAllText(AuditFile, json);
            }
            catch (Exception ex) { CoreLog.Warn($"SaveAudit : {ex.Message}"); }
        }

        public List<IntrusionEvent> GetAuditHistory()
        {
            lock (_alertsLock) return _auditHistory.ToList();
        }

        public List<AuditGroupedEntry> GetAuditHistoryGrouped()
        {
            lock (_alertsLock)
            {
                return _auditHistory
                    .GroupBy(a => new
                    {
                        a.Pid,
                        a.RemoteIp,
                        a.LocalPort,
                        a.RemotePort,
                        ProcessName = a.ProcessName ?? ""
                    })
                    .Select(g =>
                    {
                        var first = g.OrderBy(x => x.Timestamp).First();
                        var last  = g.OrderBy(x => x.Timestamp).Last();
                        var mostSevere = g.OrderByDescending(x => (int)x.Severity).First();

                        // GeoIP sur l'IP distante du groupe
                        string? country = null, countryCode = null, isp = null, org = null, reverseDns = null;
                        if (_geoIp != null && _geoIp.IsEnabled && !string.IsNullOrWhiteSpace(last.RemoteIp))
                        {
                            var geo = _geoIp.TryGetCached(last.RemoteIp);
                            if (geo != null)
                            {
                                country     = geo.Country;
                                countryCode = geo.CountryCode;
                                isp         = geo.Isp;
                                org         = geo.Org;       
                                reverseDns  = geo.ReverseDns;
                            }
                            else
                            {
                                _geoIp.ResolveInBackground(last.RemoteIp);
                            }
                        }

                        return new AuditGroupedEntry
                        {
                            FirstSeen       = first.Timestamp,
                            LastSeen        = last.Timestamp,
                            Count           = g.Count(),
                            Severity        = mostSevere.Severity,
                            Source          = last.Source,
                            RemoteIp        = last.RemoteIp,
                            RemotePort      = last.RemotePort,
                            LocalPort       = last.LocalPort,
                            Pid             = last.Pid,
                            ProcessName     = last.ProcessName,
                            ProcessPath     = last.ProcessPath,
                            TrustReason     = mostSevere.TrustReason,
                            Details         = mostSevere.Details,
                            IsKnownScanner  = g.Any(x => x.IsKnownScanner),
                            Country         = country,
                            CountryCode     = countryCode,
                            Isp             = isp,
                            Org             = org,          
                            ReverseDns      = reverseDns,                        
                            IsOutbound      = last.IsOutbound,

                            // Sans cette ligne, Origin restait Unknown et le badge du
                            // tableau affichait son tiret par défaut : la colonne « Origine »
                            // semblait vide alors que les événements, eux, la portaient.
                            Origin          = g.Select(x => x.Origin)
                                               .FirstOrDefault(o => o != IpOrigin.Unknown)
                        };
                    })
                    .OrderByDescending(x => x.LastSeen)
                    .ToList();
            }
        }
        
        public void ClearAudit()
        {
            lock (_alertsLock) _auditHistory.Clear();
            SaveAudit();
            CoreLog.Info("Historique d'audit (whitelist) vidé");
        }
        
        public async Task<GlobalStats> GetStatsAsync(int topIps = 30, int topCountries = 15)
        {
            // _geoIp est initialisé dans le constructeur — jamais null en pratique.
            // Le check défensif précédent créait une 2ᵉ instance non disposée (fuite HttpClient).
            return await StatsBuilder.BuildAsync(this, _geoIp!, topIps, topCountries,
                autoBlockMode: _settings.AutoBlock);
        }
        
        /// <summary>Motifs de scanners configurés, pour les statistiques.</summary>
        internal string[] GetScannerPatterns() => _settings.ScannerPatterns ?? Array.Empty<string>();

        /// <summary>
        /// Marque une IP comme "Safe" manuellement (bouton "Safe ?" du tableau 1).
        /// - Migre toutes les alertes ToCheck de cette IP vers _auditHistory.
        /// - Persiste un override pour que les futures alertes sur cette IP
        ///   soient automatiquement classées Safe (bypass du check JSON Microsoft).
        /// </summary>
        public bool MarkSafe(string ip)
        {
            if (string.IsNullOrWhiteSpace(ip)) return false;

            int migrated = 0;
            lock (_alertsLock)
            {
                var toMigrate = _activeIntrusions
                    .Where(a => string.Equals(a.RemoteIp, ip, StringComparison.OrdinalIgnoreCase)
                             && a.Severity == Severity.ToCheck)
                    .ToList();

                foreach (var evt in toMigrate)
                {
                    _activeIntrusions.Remove(evt);
                    _alerts.Remove(evt);

                    evt.Severity = Severity.Safe;
                    evt.TrustReason = "Marqué Safe manuellement";
                    if (evt.Message?.StartsWith("[À VÉRIFIER]") == true)
                        evt.Message = evt.Message.Substring("[À VÉRIFIER] ".Length);

                    _auditHistory.Add(evt);
                    migrated++;
                }

                if (_auditHistory.Count > 500) _auditHistory.RemoveAt(0);
                _manualSafeIps[ip] = DateTime.UtcNow;
            }

            SaveAudit();
            SaveHistory();
            SaveManualSafeIps();
            CoreLog.Info($"[SAFE?] {ip} → Safe (manuel, {migrated} alerte(s) migrée(s))");
            return migrated > 0;
        }

        private void LoadManualSafeIps()
        {
            try
            {
                if (!File.Exists(ManualSafeFile))
                {
                    SaveManualSafeIps();
                    return;
                }
                var json = File.ReadAllText(ManualSafeFile);
                var dict = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, DateTime>>(json);
                if (dict == null) return;
                foreach (var kv in dict) _manualSafeIps[kv.Key] = kv.Value;
                CoreLog.Info($"[SAFE?] {dict.Count} override(s) 'Safe' chargé(s)");
            }
            catch (Exception ex) { CoreLog.Warn($"LoadManualSafeIps : {ex.Message}"); }
        }

        private void SaveManualSafeIps()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(ManualSafeFile)!);
                var json = System.Text.Json.JsonSerializer.Serialize(
                    _manualSafeIps.ToDictionary(kv => kv.Key, kv => kv.Value),
                    new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(ManualSafeFile, json);
            }
            catch (Exception ex) { CoreLog.Warn($"SaveManualSafeIps : {ex.Message}"); }
        }
        // ═══════════════════════════════════════════════════════════════════════
        //  Migration des données persistées
        //  Objectif : mettre à jour les anciens enregistrements avec les nouveaux
        //  champs (IsOutbound, Severity Bot/Crawler/Safe/ToCheck...) sans perdre
        //  les données existantes.
        // ═══════════════════════════════════════════════════════════════════════
        private void MigrateDataIfNeeded()
        {
            int currentVersion = 0;
            try
            {
                if (File.Exists(DataVersionFile))
                    currentVersion = int.Parse(File.ReadAllText(DataVersionFile).Trim());
            }
            catch { }

            if (currentVersion >= CurrentDataVersion)
                return;

            CoreLog.Info($"[MIGRATION] Données v{currentVersion} → v{CurrentDataVersion} — début");

            try
            {
                MigrateIntrusionEvents(_alerts, "alert_history");
                MigrateIntrusionEvents(_activeIntrusions, "active_intrusions");
                MigrateIntrusionEvents(_auditHistory, "audit_history");
                MigrateBlockedIps(_blockedIps);

                SaveHistory();
                SaveAudit();
                SaveBlockedIps();

                Directory.CreateDirectory(Path.GetDirectoryName(DataVersionFile)!);
                File.WriteAllText(DataVersionFile, CurrentDataVersion.ToString());

                CoreLog.Info($"[MIGRATION] Terminée avec succès");
            }
            catch (Exception ex)
            {
                CoreLog.Error($"[MIGRATION] Échec : {ex.Message}");
            }
        }

        /// <summary>
        /// Requalifie en Bot les entrées encore classées Safe alors que leur IP
        /// appartient à la liste Google officielle.
        ///
        /// Concerne l'historique, les intrusions actives et l'audit : avant la
        /// distinction Bot / Safe, toutes les IP critiques étaient rangées en Safe,
        /// si bien que la sévérité Bot n'apparaissait jamais dans les tableaux.
        ///
        /// Idempotente : seules les entrées encore en Safe sont examinées. Elle ne
        /// fait rien si les plages Google sont désactivées, faute de pouvoir trancher.
        /// </summary>
        private void MigrateGoogleSafeToBot()
        {
            if (_googleRanges?.IsEnabled != true) return;

            int changed = 0;

            lock (_alertsLock)
            {
                changed += RequalifyGoogleSafeAsBot(_auditHistory);
                changed += RequalifyGoogleSafeAsBot(_alerts);
                changed += RequalifyGoogleSafeAsBot(_activeIntrusions);
            }

            if (changed == 0) return;

            SaveAudit();
            SaveHistory();

            CoreLog.Info($"[MIGRATION] {changed} entrée(s) Safe → Bot " +
                         $"(IP de la liste Google officielle)");
        }

        private int RequalifyGoogleSafeAsBot(List<IntrusionEvent> events)
        {
            int changed = 0;

            foreach (var evt in events)
            {
                if (evt.Severity != Severity.Safe) continue;
                if (string.IsNullOrWhiteSpace(evt.RemoteIp)) continue;
                if (_googleRanges?.IsGoogleIp(evt.RemoteIp!) != true) continue;

                evt.Severity = Severity.Bot;
                evt.TrustReason = "Robot officiel Google (liste officielle)";
                evt.TrustedList = "Google";

                if (!string.IsNullOrEmpty(evt.Message))
                    evt.Message = evt.Message.Replace("[WHITELIST]", "[BOT]");

                changed++;
            }

            return changed;
        }

        private void MigrateIntrusionEvents(List<IntrusionEvent> events, string label)
        {
            int mOutbound = 0, mSeverity = 0;

            foreach (var evt in events)
            {
                // ─── IsOutbound ───
                if (!evt.IsOutbound && IsLikelyOutboundSource(evt.Source))
                {
                    evt.IsOutbound = true;
                    mOutbound++;
                }

                // ─── Severity : re-classification complète ───
                var newSev = ReclassifySeverity(
                    evt.RemoteIp,
                    evt.Severity,
                    evt.Source,
                    evt.IsKnownScanner);

                if (newSev != evt.Severity)
                {
                    evt.Severity = newSev;
                    mSeverity++;
                }
            }

            if (mOutbound > 0 || mSeverity > 0)
            {
                CoreLog.Info($"[MIGRATION] {label} : {mOutbound} IsOutbound, " +
                             $"{mSeverity} Severity réparée ({events.Count} événements)");
            }
        }

        private void MigrateBlockedIps(List<BlockedIpInfo> blockedList)
        {
            int mOutbound = 0, mSeverity = 0;

            foreach (var b in blockedList)
            {
                // IsOutbound
                if (!b.IsOutbound && IsLikelyOutboundSource(b.Source))
                {
                    b.IsOutbound = true;
                    mOutbound++;
                }

                // Severity : ne pas toucher si override manuel
                if (b.ManualSeverity.HasValue) continue;

                var newSev = ReclassifySeverity(
                    b.Ip,
                    Enum.TryParse<Severity>(b.Severity, out var sev) ? sev : Severity.Warning,
                    b.Source,
                    b.IsKnownScanner);

                string newSevStr = newSev.ToString();
                if (b.Severity != newSevStr)
                {
                    b.Severity = newSevStr;
                    mSeverity++;
                }
            }

            if (mOutbound > 0 || mSeverity > 0)
            {
                CoreLog.Info($"[MIGRATION] blocked_ips : {mOutbound} IsOutbound, " +
                             $"{mSeverity} Severity réparée ({blockedList.Count} IPs)");
            }
        }

        /// <summary>
        /// Re-classifie une sévérité en ré-appliquant la logique de AddIntrusion
        /// (Safe/ToCheck/Bot/Crawler), mais sans créer d'alerte.
        /// Utilisé uniquement par la migration.
        /// </summary>
        private Severity ReclassifySeverity(
            string? remoteIp,
            Severity currentSeverity,
            string? source,
            bool isKnownScanner)
        {
            if (string.IsNullOrWhiteSpace(remoteIp))
                return currentSeverity;

            // 1. Override manuel "Safe ?" → Safe
            if (_manualSafeIps.ContainsKey(remoteIp))
                return Severity.Safe;

            // 2. Microsoft-like
            if (FirewallHelper.IsMicrosoftLike(remoteIp))
            {
                if (_msRanges?.IsMicrosoftIp(remoteIp) == true)
                    return Severity.Safe;

                // 52.0.0.0/8 est aussi une des plages d'Amazon : une IP AWS qui y
                // tombe n'est pas un doute Microsoft, elle suit le classement
                // commun — et redevient Critique si elle est dans la liste noire.
                if (_awsRanges?.IsAwsIp(remoteIp) != true)
                    return Severity.ToCheck;
            }
            // 3. Autres IP critiques (Cloudflare / réseau local) → Safe
            else if (FirewallHelper.IsCriticalIp(remoteIp))
                return Severity.Safe;

            // 4. Google officiel → Bot
            if (_googleRanges?.IsGoogleIp(remoteIp) == true)
                return Severity.Bot;

            // 5. Crawler générique (Yandex, Baidu...) → Crawler
            var gi = _geoIp?.TryGetCached(remoteIp);
            if (PatternMatcher.MatchesAny(new[] { gi?.Isp, gi?.Org },
                                          _settings.CrawlerPatterns,
                                          accepterNomDeFournisseur: true))
                return Severity.Crawler;

            // ═══════════════════════════════════════════════════════════════
            // 6. NOUVEAU : Scanners (Palo Alto, Shodan, Censys...) → Trusted
            //    Doit passer AVANT le Critical du détecteur Blacklist
            // ═══════════════════════════════════════════════════════════════
            if (isKnownScanner ||
                PatternMatcher.MatchesAny(new[] { gi?.Isp, gi?.Org },
                                          _settings.ScannerPatterns,
                                          accepterNomDeFournisseur: true))
                return Severity.Trusted;

            // 6 bis. Liste noire IPsum → Critical. Une sévérité enregistrée
            // indéterminée (ToCheck d'un ancien classement) ne doit pas empêcher
            // le verdict de la liste.
            if (_threatIntel?.IsBlacklisted(remoteIp) == true)
                return Severity.Critical;

            // 7. Détecteur critique → conserver
            if (currentSeverity == Severity.Critical || currentSeverity == Severity.High)
                return currentSeverity;

            // 8. Domaine malveillant → Critical
            if (PatternMatcher.MatchesAny(new[] { gi?.Isp, gi?.Org },
                                          _settings.CriticalPatterns))
                return Severity.Critical;

            // 9. Safe patterns → Safe
            if (PatternMatcher.MatchesAny(new[] { gi?.Isp, gi?.Org },
                                          _settings.SafePatterns))
                return Severity.Safe;

            // 10. Défaut
            return Severity.Warning;
        }

        private static bool IsLikelyOutboundSource(string? source)
        {
            if (string.IsNullOrWhiteSpace(source)) return false;
            return source.Contains("UntrustedProcess", StringComparison.OrdinalIgnoreCase)
                || source.Contains("Beaconing", StringComparison.OrdinalIgnoreCase)
                || source.Contains("SuspiciousOutbound", StringComparison.OrdinalIgnoreCase);
        }
        
        /// <summary>
        /// Re-classifie toutes les IPs bloquées qui matchent un pattern récemment ajouté.
        /// Appelé après AddPattern() pour mettre à jour les badges existants.
        /// </summary>
        public int ReclassifyBlockedIpsByPattern(string pattern)
        {
            if (string.IsNullOrWhiteSpace(pattern)) return 0;

            string normalized = pattern.Trim().ToLowerInvariant();
            int updated = 0;

            lock (_alertsLock)
            {
                foreach (var b in _blockedIps)
                {
                    if (b.IsProcess) continue;
                    if (b.ManualSeverity.HasValue) continue;   // ne pas toucher aux overrides manuels

                    // Vérifie si l'IP matche le pattern (via ISP, Org ou ReverseDns)
                    bool matches =
                        (!string.IsNullOrWhiteSpace(b.Isp)        && b.Isp.Contains(normalized, StringComparison.OrdinalIgnoreCase)) ||
                        (!string.IsNullOrWhiteSpace(b.Org)        && b.Org.Contains(normalized, StringComparison.OrdinalIgnoreCase)) ||
                        (!string.IsNullOrWhiteSpace(b.ReverseDns) && b.ReverseDns.Contains(normalized, StringComparison.OrdinalIgnoreCase)) ||
                        string.Equals(b.Ip, pattern, StringComparison.OrdinalIgnoreCase);

                    if (!matches) continue;

                    var newSev = ReclassifySeverity(
                        b.Ip,
                        Enum.TryParse<Severity>(b.Severity, out var sev) ? sev : Severity.Warning,
                        b.Source,
                        b.IsKnownScanner);

                    string newSevStr = newSev.ToString();
                    if (b.Severity != newSevStr)
                    {
                        b.Severity = newSevStr;
                        updated++;
                    }
                }
            }

            if (updated > 0)
            {
                SaveBlockedIps();
                CoreLog.Info($"[PATTERN] {updated} IP(s) bloquée(s) re-classifiée(s) après ajout du pattern '{pattern}'");
            }

            return updated;
        }        
    }
    
    public class ProblemItem
    {
        public DateTime Timestamp { get; set; }
        public string Severity { get; set; } = "";
        public string Category { get; set; } = "";
        public string Message { get; set; } = "";
    }
    
    public sealed class LastBlockInfo
    {
        public string Ip { get; set; } = "";
        public string? Detector { get; set; }
        public DateTime Timestamp { get; set; }
        public bool Automatic { get; set; }
    }    
}