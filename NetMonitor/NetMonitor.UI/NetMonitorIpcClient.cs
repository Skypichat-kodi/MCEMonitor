using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace NetMonitor.UI
{
    // ============================================================
    //  Modèles de réponse
    // ============================================================

    public class NetStatus
    {
        public bool running { get; set; }
        public DateTime lastUpdate { get; set; }
        public string worstSeverity { get; set; } = "ok";
        public int alertCount { get; set; }
        public int connectionCount { get; set; }

        /// <summary>actif, desactive ou conflit.</summary>
        public string winDivert { get; set; } = "";

        /// <summary>Exécutable qui a fait suspendre la capture, s'il y en a un.</summary>
        public string winDivertConflit { get; set; } = "";
    }

    public class NetAlert
    {
        public DateTime timestamp   { get; set; }
        public string? source       { get; set; }
        public string? severity     { get; set; }
        public string? message      { get; set; }
        public string? remoteIp     { get; set; }
        public int remotePort       { get; set; }
        public int localPort        { get; set; }
        public int pid              { get; set; }
        public string? processName  { get; set; }
        public string? processPath  { get; set; }
        public string? trustReason  { get; set; }
        public string? details      { get; set; }
        public bool isKnownScanner  { get; set; }
        public string? country      { get; set; }
        public string? countryCode  { get; set; }
        public string? isp          { get; set; }
        public string? org          { get; set; }       
        public string? reverseDns   { get; set; }              
        public bool isOutbound      { get; set; }
        public string? origin       { get; set; }           
        public string voie          { get; set; } = "";
        public List<string> voies { get; set; } = new List<string>();
        public int ipsumNiveau      { get; set; }
    }

    public class NetConnection
    {
        public int pid              { get; set; }
        public string? processName  { get; set; }
        public string localIp       { get; set; } = "";
        public int localPort        { get; set; }
        public string remoteIp      { get; set; } = "";
        public int remotePort       { get; set; }
        public string protocol      { get; set; } = "Tcp";
        public DateTime timestamp   { get; set; }
    }

    public class NetProblem
    {
        public DateTime timestamp   { get; set; }
        public string severity      { get; set; } = "";
        public string category      { get; set; } = "";
        public string message       { get; set; } = "";
    }

    public class NetConfig
    {
        public int portScanWindowSeconds        { get; set; }
        public int portScanThreshold            { get; set; }
        public int beaconWindowSeconds          { get; set; }
        public int beaconMinHits                { get; set; }
        public double beaconJitterTolerancePct  { get; set; }
        public bool autoBlock                   { get; set; }
        public bool autoBlockCritical           { get; set; }
        public bool autoBlockWarning            { get; set; }
        public bool blockKnownScanners          { get; set; }
        public bool emailDigestEnabled          { get; set; }
        public int  emailDigestIntervalMinutes  { get; set; }
        public string[] ignoredNetworks         { get; set; } = Array.Empty<string>();
        public bool disableFilters              { get; set; }
        public int blacklistLevel               { get; set; }             
        public DateTime blacklistLastUpdate     { get; set; }  

        // Scanners de recherche (Trusted) ---
        public string[] scannerPatterns             { get; set; } = Array.Empty<string>();
        public bool blockBots                       { get; set; }
        public bool blockCrawlers                   { get; set; }
        public bool googleIpRangeEnabled            { get; set; }
        public int  googleIpRangeRefreshHours       { get; set; }
        public bool microsoftIpRangeEnabled         { get; set; }
        public int  microsoftIpRangeRefreshHours    { get; set; }        
        public bool awsIpRangeEnabled               { get; set; }
        public int  awsIpRangeRefreshHours          { get; set; }
        public string microsoftIpRangeUrl           { get; set; } = "";
        public string googleIpRangeUrlCommon        { get; set; } = "";
        public string googleIpRangeUrlSpecial       { get; set; } = "";
        public string googleIpRangeUrlUser          { get; set; } = "";
        public string awsIpRangeUrl                 { get; set; } = "";

        // ═══════════════════════════════════════════════════════════
        //  Patterns de classification (une seule définition chacun)
        // ═══════════════════════════════════════════════════════════
        public string[] safePatterns            { get; set; } = Array.Empty<string>();
        public string[] criticalPatterns        { get; set; } = Array.Empty<string>();
        public string[] crawlerPatterns         { get; set; } = Array.Empty<string>();

        // Pilote de capture
        public bool winDivertEnabled            { get; set; } = true;
        public string[] driverConflictProcesses { get; set; } = Array.Empty<string>();
        public string[] whitelistPatterns       { get; set; } = Array.Empty<string>();

        // Protection des ports (pare-feu)
        public PortGuardRuleDto[] portGuardRules { get; set; } = Array.Empty<PortGuardRuleDto>();
    }

    /// <summary>Une ligne de la table « Protection des ports » : port + hôte autorisé.</summary>
    public class PortGuardRuleDto
    {
        public int    port { get; set; }
        public string hote { get; set; } = "";
    }

    public class NetWebStatus
    {
        public bool enabled         { get; set; }
        public int port             { get; set; }
        public string username      { get; set; } = "";
        public string? password     { get; set; }
    }

    public class AppartenanceListeDto
    {
        public string Nom      { get; set; } = "";
        public bool   Presente { get; set; }
        public string Libelle  { get; set; } = "";
        public string Ton      { get; set; } = "";
    }

    /// <summary>L'AS d'une IP et ses voisins de routage — l'arbre de la fiche.</summary>
    public class AsInfoDto
    {
        public int    Asn          { get; set; }
        public string Nom          { get; set; } = "";
        public string Prefixe      { get; set; } = "";
        public int    NombreAmonts { get; set; }
        public int    NombreAvals  { get; set; }
        public int    NombrePairs  { get; set; }
        public List<AsVoisinDto>? Amonts { get; set; }
        public List<AsVoisinDto>? Avals  { get; set; }
        public List<AsVoisinDto>? Pairs  { get; set; }
        public DateTime ResoluLe   { get; set; }
    }

    /// <summary>Un AS voisin — l'autre extrémité d'un lien de routage.</summary>
    public class AsVoisinDto
    {
        public int    Asn   { get; set; }
        public string Nom   { get; set; } = "";
        public long   Power { get; set; }
        public List<AsVoisinDto>? Amonts { get; set; }
    }

    /// <summary>Tout ce que le service sait d'une adresse — fiche « + ».</summary>
    public class IpDetailsDto
    {
        public string   Ip                  { get; set; } = "";

        /// <summary>Origine de l'adresse (Scanner, Blacklist, Microsoft…) — colore le bandeau.</summary>
        public string   Origine             { get; set; } = "";

        // Blocage
        public bool     EstBloquee          { get; set; }
        public DateTime? BloqueeLe          { get; set; }
        public string?  BloquePar           { get; set; }
        public string?  SeveriteBloquee     { get; set; }
        public string?  OrigineBloquee      { get; set; }
        public string?  RaisonBlocage       { get; set; }
        public string?  DetailsBlocage      { get; set; }
        public string?  SeveriteManuelle    { get; set; }
        public DateTime? SeveriteManuelleLe { get; set; }

        // Tentatives
        public int      Tentatives          { get; set; }
        public DateTime? PremiereTentative  { get; set; }
        public DateTime? DerniereTentative  { get; set; }

        // Activité
        public int      NombreAlertes       { get; set; }
        public int      NombreActives       { get; set; }
        public int      NombreIgnorees      { get; set; }
        public DateTime? PremiereVue        { get; set; }
        public DateTime? DerniereVue        { get; set; }
        public string?  DerniereSeverite    { get; set; }
        public string?  DernierDetecteur    { get; set; }
        public string?  DerniereRaison      { get; set; }
        public bool     EstSortant          { get; set; }
        public bool     EstReponse          { get; set; }
        public List<string>? Processus      { get; set; }

        // Connexion observée
        public int      DernierPortDistant  { get; set; }
        public int      DernierPortLocal    { get; set; }
        public List<int>? PortsDistants     { get; set; }
        public List<int>? PortsLocaux       { get; set; }
        public int      Pid                 { get; set; }
        public string?  CheminProcessus     { get; set; }

        // Géolocalisation
        public string?  Pays                { get; set; }
        public string?  CodePays            { get; set; }
        public string?  Ville               { get; set; }
        public string?  Fai                 { get; set; }
        public string?  Organisation        { get; set; }
        public string?  NomInverse          { get; set; }
        public DateTime? ResoluLe           { get; set; }

        // Confiance
        public bool     EstScannerConnu     { get; set; }
        public bool     SafeManuel          { get; set; }
        public List<AppartenanceListeDto>? Listes { get; set; }

        // Réseau (AS)
        public AsInfoDto? As              { get; set; }

        // Réputation IPsum : nombre de listes noires où l'adresse figure (0 absente)
        public int IpsumNiveau            { get; set; }

        // Voie de capture de la dernière alerte : "ETW" ou "WinDivert"
        public string Voie                { get; set; } = "";
        public List<string> Voies         { get; set; } = new List<string>();
    }

    public class BlockedIpDto
    {
        public string Ip                        { get; set; } = "";
        public DateTime BlockedAt               { get; set; }
        public string Source                    { get; set; } = "";
        public string Message                   { get; set; } = "";
        public string? Details                  { get; set; }
        public string Severity                  { get; set; } = "-";
        public bool IsProcess                   { get; set; }
        public string? ProcessPath              { get; set; }
        public string? ManualSeverity           { get; set; }
        public DateTime? ManualSeveritySetAt    { get; set; }
        public bool IsKnownScanner              { get; set; }
        public string? Country                  { get; set; }
        public string? CountryCode              { get; set; }
        public string? Isp                      { get; set; }
        public bool IsOutbound                  { get; set; }
        public string? Org                      { get; set; }
        public string? ReverseDns               { get; set; }
        public string? Origin                   { get; set; }        
        public string Voie                      { get; set; } = "";
        public List<string> Voies { get; set; } = new List<string>();
        public int IpsumNiveau                  { get; set; }
    }

    /// <summary>
    /// Un blocage qui ne serait plus décidé aujourd'hui : l'IP n'est plus dans la
    /// blacklist et sa sévérité recalculée ne déclenche plus le blocage automatique.
    /// </summary>
    public class ObsoleteBlockDto
    {
        public string ip       { get; set; } = "";
        public string severity { get; set; } = "";
        public string source   { get; set; } = "";
        public string reason   { get; set; } = "";
    }

    /// <summary>Résultat d'une réanalyse des blocages existants.</summary>
    public class ReevaluationReportDto
    {        public int analysed        { get; set; }
        public int reclassified    { get; set; }
        public int manualOverrides { get; set; }
        public List<ObsoleteBlockDto> obsolete { get; set; } = new();
    }

    /// <summary>Résultat d'une réinitialisation complète.</summary>
    public class ResetAllDto
    {
        public string status            { get; set; } = "";
        public int    ipsLiberees       { get; set; }
        public int    fichiersSupprimes { get; set; }
    }

    public class BlockedIpRetryDto
    {
        public string Ip                        { get; set; } = "";
        public string OriginalDetector          { get; set; } = "-";
        public DateTime BlockedAt               { get; set; }
        public DateTime FirstRetryAt            { get; set; }
        public DateTime LastRetryAt             { get; set; }
        public int RetryCount                   { get; set; }
        public string Severity                  { get; set; } = "-";
        public string? Country                  { get; set; }
        public string? CountryCode              { get; set; }
        public string? Isp                      { get; set; }
        public string? Org                      { get; set; }   
        public string? ReverseDns               { get; set; }
        public string? ManualSeverity           { get; set; }
        public DateTime? ManualSeveritySetAt    { get; set; }
        public bool IsOutbound                  { get; set; }
        public string? Origin                   { get; set; }     
        public string Voie                      { get; set; } = "";
        public List<string> Voies { get; set; } = new List<string>();
        public int IpsumNiveau                  { get; set; }
    }

    // ============================================================
    //  Statistiques (miroir de StatsBlock côté serveur)
    // ============================================================
    public class IpStatDto
    {
        public string Ip                { get; set; } = "";
        public int Count                { get; set; }
        public DateTime FirstSeen       { get; set; }
        public DateTime LastSeen        { get; set; }
        public string MaxSeverity       { get; set; } = "ok";
        public List<string> Detectors   { get; set; } = new();
        public string? Country          { get; set; }
        public string? CountryCode      { get; set; }
        public string? City             { get; set; }
        public string? Isp              { get; set; }
        public string? ReverseDns       { get; set; }
        public bool IsPrivate           { get; set; }
    }

    public class CountryStatDto
    {
        public string Country       { get; set; } = "";
        public string CountryCode   { get; set; } = "";
        public int Count            { get; set; }
        public int DistinctIps      { get; set; }
    }

    public class DetectorStatDto
    {
        public string Detector  { get; set; } = "";
        public int Count        { get; set; }
    }

    public class IspStatDto
    {
        public string Isp         { get; set; } = "";
        public string Country     { get; set; } = "";
        public string CountryCode { get; set; } = "";
        public int Count          { get; set; }
    }

    public class StatsBlockDto
    {
        public int TotalAlerts                              { get; set; }
        public int DistinctIps                              { get; set; }
        public int DistinctCountries                        { get; set; }
        public string WorstSeverity                         { get; set; } = "ok";
        public List<IpStatDto> TopIps                       { get; set; } = new();
        public List<CountryStatDto> TopCountries            { get; set; } = new();
        public List<DetectorStatDto> TopDetectors           { get; set; } = new();
        public Dictionary<string, int> AlertsByCountryCode  { get; set; } = new();
        public List<IspStatDto> TopIsps                     { get; set; } = new();
    }

    /// <summary>Une organisation vue par l'agressivité de ses adresses.</summary>
    public class OrgAggressiviteDto
    {
        public string Organisation  { get; set; } = "";
        public int IpCount          { get; set; }
        public int RetryCount       { get; set; }
        public int CountryCount     { get; set; }
        public int Score            { get; set; }
        public bool EstScannerConnu { get; set; }
        public List<string> Pays    { get; set; } = new();
    }

    public class GlobalStatsDto
    {
        public int TotalAlerts                              { get; set; }
        public int DistinctIps                              { get; set; }
        public int DistinctCountries                        { get; set; }
        public string WorstSeverity                         { get; set; } = "ok";
        public DateTime GeneratedAt                         { get; set; }
        public Dictionary<string, int> SeverityCounts       { get; set; } = new();
        public bool AutoBlockMode                           { get; set; }
        public StatsBlockDto Active                         { get; set; } = new();
        public StatsBlockDto Blocked                        { get; set; } = new();
        public List<ProcessStatDto> TopProcesses            { get; set; } = new();
        public List<HourlyStatDto> ActivityByHour           { get; set; } = new();
        public Dictionary<TimeGranularity, List<TimeBucketDto>> ActivityByGranularity { get; set; } = new();
        public List<SeverityStatDto> SeverityDistribution   { get; set; } = new();
        public List<PortStatDto> TopLocalPorts              { get; set; } = new();
        public List<PortStatDto> TopRemotePorts             { get; set; } = new();
        public List<DailyStatDto> ActivityByDay             { get; set; } = new();
        public List<DetectorStatDto> TopDetectors           { get; set; } = new();

        /// <summary>Organisations classées par agressivité.</summary>
        public List<OrgAggressiviteDto> TopAggressifs       { get; set; } = new();

        /// <summary>Top FAI des IP bloquées « toutes en rouge » (Blacklist + IPsum ≥ 7 + Critical/High).</summary>
        public List<IspStatDto> TopIspsRouges              { get; set; } = new();

        /// <summary>Pays sur l'ensemble des alertes, toutes périodes.</summary>
        public List<CountryStatDto> TopCountries            { get; set; } = new();
        public Dictionary<string, int> AlertsByCountryCode  { get; set; } = new();
    }

    public class WhitelistEntryDto
    {
        public string Name          { get; set; } = "";
        public string Path          { get; set; } = "";
        public string? Sha256       { get; set; }
        public string? Publisher    { get; set; }
        public bool Enabled         { get; set; } = true;

        /// <summary>Autorisé par son seul chemin : ni empreinte ni signature vérifiées.</summary>
        public bool ConfianceParChemin { get; set; }
    }

    public class NetPendingProcess
    {
        public string processPath   { get; set; } = "";
        public string processName   { get; set; } = "";
        public string? trustReason  { get; set; }
        public string? remoteIp     { get; set; }
        public int remotePort       { get; set; }
        public int pid              { get; set; }
        public DateTime firstSeen   { get; set; }
        public DateTime lastSeen    { get; set; }
        public int count            { get; set; }
        public string severity      { get; set; } = "";
        public string? detector     { get; set; }
        public string? origin       { get; set; }
    }
    
    public class AuditGroupedDto
    {
        public DateTime FirstSeen   { get; set; }
        public DateTime LastSeen    { get; set; }
        public int Count            { get; set; }
        public string Severity      { get; set; } = "";
        public string Source        { get; set; } = "";
        public string? RemoteIp     { get; set; }
        public int RemotePort       { get; set; }
        public int LocalPort        { get; set; }
        public int Pid              { get; set; }
        public string? ProcessName  { get; set; }
        public string? ProcessPath  { get; set; }
        public string? TrustReason  { get; set; }
        public string? Details      { get; set; }
        public bool isKnownScanner  { get; set; }
        public string? Country      { get; set; }
        public string? CountryCode  { get; set; }
        public string? Isp          { get; set; }
        public string? Org          { get; set; }      
        public string? ReverseDns   { get; set; }    
        public string GroupKey      { get; set; } = "";
        public bool IsOutbound      { get; set; }
        public string? Origin       { get; set; }        
        public string? TrustedList  { get; set; }
        public string Voie          { get; set; } = "";
        public List<string> Voies { get; set; } = new List<string>();
        public int IpsumNiveau      { get; set; }
    }    

    public class PersistentProblemDto
    {
        public DateTime Timestamp   { get; set; }
        public string Severity      { get; set; } = "";
        public string Category      { get; set; } = "";
        public string Message       { get; set; } = "";
    }

    public class ProcessStatDto
    {
        public string ProcessName   { get; set; } = "";
        public int Count            { get; set; }
    }

    public class HourlyStatDto
    {
        public int Hour             { get; set; }
        public int Count            { get; set; }
        public int CriticalCount    { get; set; }
    }

    public class SeverityStatDto
    {
        public string Severity      { get; set; } = "";
        public int Count            { get; set; }
    }

    public class PortStatDto
    {
        public int Port                     { get; set; }
        public int Count                    { get; set; }
        public List<string> TopDetectors    { get; set; } = new();
    }

    public class DailyStatDto
    {
        public int DayOfWeek    { get; set; }
        public string DayName   { get; set; } = "";
        public int Count        { get; set; }
    }

    // ═══════════════════════════════════════════════════════════════
    //  Granularités temporelles (miroir de TimeBucket côté service)
    // ═══════════════════════════════════════════════════════════════
    public enum TimeGranularity { Hour, Day, Week, Month, Year }

    public class TimeBucketDto
    {
        public DateTime BucketStart   { get; set; }
        public string   Label         { get; set; } = "";
        public int      Count         { get; set; }
        public int      CriticalCount { get; set; }
    }
    
    // ============================================================
    //  Client IPC
    // ============================================================
    public static class NetMonitorIpcClient
    {
        private const string PIPE_NAME = "MCEMonitor_NetMonitorPipe";
        private const int GLOBAL_TIMEOUT_MS = 3000;

        /// <summary>
        /// Délai des commandes qui prennent du temps : réévaluation d'un millier d'IP
        /// avec recréation des règles de pare-feu, analyse forcée, export PDF.
        /// Trois secondes n'y suffisaient pas, et le client abandonnait pendant que le
        /// service travaillait encore — d'où « le service n'a pas répondu » et un tuyau
        /// cassé côté service.
        /// </summary>
        private const int LONG_TIMEOUT_MS = 120_000;

        private static readonly SemaphoreSlim _ipcLock = new(1, 1);

        private static async Task<string?> SendCommand(string command, int timeoutMs = GLOBAL_TIMEOUT_MS)
        {
            await _ipcLock.WaitAsync();
            try
            {
                using var cts = new CancellationTokenSource(timeoutMs);
                return await SendCommandInternal(command, cts.Token);
            }
            catch { return null; }
            finally { _ipcLock.Release(); }
        }

        private static async Task<string?> SendCommandInternal(string command, CancellationToken token)
        {
            using var client = new NamedPipeClientStream(
                ".", PIPE_NAME, PipeDirection.InOut, PipeOptions.Asynchronous);

            try { await client.ConnectAsync(1500, token); }
            catch { return null; }

            if (!client.IsConnected) return null;

            client.ReadMode = PipeTransmissionMode.Byte;

            byte[] cmdBytes = Encoding.UTF8.GetBytes(command);
            await client.WriteAsync(cmdBytes, 0, cmdBytes.Length, token);
            await client.FlushAsync(token);

            byte[] buffer = new byte[16384];
            using var mem = new MemoryStream();

            while (true)
            {
                int bytesRead = await client.ReadAsync(buffer, 0, buffer.Length, token);
                if (bytesRead <= 0) break;
                mem.Write(buffer, 0, bytesRead);
            }

            return Encoding.UTF8.GetString(mem.ToArray());
        }

        private static T? Deserialize<T>(string? json) where T : class
        {
            if (string.IsNullOrWhiteSpace(json)) return null;

            try
            {
                return JsonSerializer.Deserialize<T>(json,
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            }
            catch (Exception ex)
            {
                // ⚠ Ne plus avaler silencieusement : on log pour diagnostiquer
                // immédiatement un mismatch de contrat IPC (enum vs string, etc.)
                CoreLog.Error(
                    $"Deserialize<{typeof(T).Name}> FAIL : {ex.GetType().Name} — {ex.Message}");

                string preview = json.Length > 500 ? json.Substring(0, 500) + "…" : json;
                CoreLog.Error($"JSON reçu (aperçu) : {preview}");

                return null;
            }
        }

        private static bool IsOk(string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) return false;
            return json.Contains("\"status\":\"ok\"") ||
                   json.Contains("\"status\": \"ok\"");
        }

        // ---------- Status / Listes ----------

        public static async Task<NetStatus?> GetStatus()
            => Deserialize<NetStatus>(await SendCommand("get-status"));

        public static async Task<List<NetAlert>?> GetActiveIntrusions()
            => Deserialize<List<NetAlert>>(await SendCommand("get-active"));

        public static async Task<List<NetAlert>?> GetAlerts()
            => Deserialize<List<NetAlert>>(await SendCommand("get-alerts"));

        public static async Task<List<BlockedIpDto>?> GetBlockedIps()
            => Deserialize<List<BlockedIpDto>>(await SendCommand("get-blocked"));

        public static async Task<IpDetailsDto?> GetIpDetailsAsync(string ip)
            => Deserialize<IpDetailsDto>(await SendCommand("get-ip-details " + ip));

        public static async Task<List<NetConnection>?> GetConnections()
            => Deserialize<List<NetConnection>>(await SendCommand("get-connections"));

        public static async Task<List<NetProblem>?> GetProblems()
            => Deserialize<List<NetProblem>>(await SendCommand("get-problems"));

        public static async Task<NetConfig?> GetConfig()
            => Deserialize<NetConfig>(await SendCommand("get-config"));

        public static async Task<NetWebStatus?> GetWebStatus()
            => Deserialize<NetWebStatus>(await SendCommand("get-web-status"));

        public static async Task<List<BlockedIpRetryDto>?> GetBlockedIpRetriesAsync()
            => Deserialize<List<BlockedIpRetryDto>>(await SendCommand("get-blocked-retries"));
            
        public static async Task<List<WhitelistEntryDto>?> GetWhitelistAsync()
            => Deserialize<List<WhitelistEntryDto>>(await SendCommand("get-whitelist"));
            
        public static async Task<List<AuditGroupedDto>?> GetAuditHistoryGroupedAsync()
            => Deserialize<List<AuditGroupedDto>>(await SendCommand("get-audit-grouped"));                        

        public static async Task<List<PersistentProblemDto>?> GetPersistentProblemsAsync()
            => Deserialize<List<PersistentProblemDto>>(await SendCommand("get-persistent-problems"));
            
        // ---------- Actions ----------

        public static async Task<bool> ClearActiveIntrusionsAsync()
            => IsOk(await SendCommand("clear-active"));

        public static async Task<bool> ClearAlertsAsync()
            => IsOk(await SendCommand("clear-alerts"));

        public static async Task<bool> ReloadConfigAsync()
            => IsOk(await SendCommand("reload-config"));

        public static async Task<bool> ForceScanAsync()
            => IsOk(await SendCommand("force-scan", LONG_TIMEOUT_MS));

        /// <summary>
        /// Retire l IP des intrusions actives, sans la bloquer ni la whitelister :
        /// si elle revient, elle réapparaîtra.
        /// </summary>
        public static async Task<bool> IgnoreIpAsync(string ip)
            => IsOk(await SendCommand($"ignore-ip {ip}"));

        public static async Task<bool> UnblockIpAsync(string ip)
            => IsOk(await SendCommand($"unblock-ip {ip}", LONG_TIMEOUT_MS));

        /// <summary>Réanalyse les blocages existants et renvoie le rapport.</summary>
        public static async Task<ReevaluationReportDto?> ReevaluateBlockedAsync()
            => Deserialize<ReevaluationReportDto>(await SendCommand("reevaluate-blocked", LONG_TIMEOUT_MS));

        public static async Task<bool> ClearBlockedIpRetriesAsync()
            => IsOk(await SendCommand("clear-blocked-retries"));

        /// <summary>
        /// Réinitialisation complète : IP libérées, historiques vidés, fichiers d état
        /// supprimés, réglages d usine. Le serveur web n est pas touché.
        /// Renvoie le bilan, ou null si le service n a pas répondu.
        /// </summary>
        public static async Task<ResetAllDto?> ResetAllAsync()
            => Deserialize<ResetAllDto>(await SendCommand("reset-all", LONG_TIMEOUT_MS));

        /// <summary>Demande l arrêt du service. Il sort de lui-même en une seconde.</summary>
        public static async Task<bool> ShutdownAsync()
            => IsOk(await SendCommand("shutdown"));
            
        public static async Task<bool> RemoveWhitelistEntryAsync(string path)
            => IsOk(await SendCommand($"unwhitelist-process {path}"));

        public static async Task<bool> ToggleWhitelistEntryAsync(string path, bool enabled)
        {
            string payload = EncodeB64Payload(new { path, enabled });
            return IsOk(await SendCommand($"toggle-whitelist-entry-b64 {payload}"));
        }         

        public static async Task<bool> ClearPersistentProblemsAsync()
            => IsOk(await SendCommand("clear-persistent-problems"));
            
        public static async Task<bool> RestartComputerAsync()
            => IsOk(await SendCommand("restart-computer"));
            
        public static async Task<bool> RevokeTrustedDevicesAsync()
            => IsOk(await SendCommand("revoke-trusted-devices"));            

        public class TrustedDeviceDto
        {
            public string Fingerprint { get; set; } = "";
            public string UserAgent   { get; set; } = "";
            public DateTime CreatedAt { get; set; }
            public DateTime ExpiresAt { get; set; }
        }

        public static async Task<List<TrustedDeviceDto>?> GetTrustedDevicesAsync()
        {
            string? json = await SendCommand("get-trusted-devices");
            if (string.IsNullOrWhiteSpace(json)) return null;

            try
            {
                return JsonSerializer.Deserialize<List<TrustedDeviceDto>>(json,
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            }
            catch { return null; }
        }

        public static async Task<bool> RevokeTrustedDeviceAsync(string fingerprint)
            => IsOk(await SendCommand($"revoke-trusted-device {fingerprint}"));

        /// <summary>
        /// Encode un objet en JSON puis base64. Le résultat ne contient que
        /// [A-Za-z0-9+/=], donc aucun conflit possible avec les séparateurs
        /// IPC (|, &, =, espaces, retours ligne…).
        /// </summary>
        private static string EncodeB64Payload(object payload)
        {
            string json = JsonSerializer.Serialize(payload);
            return Convert.ToBase64String(Encoding.UTF8.GetBytes(json));
        }

        public static async Task<bool> RestoreDefaultPatternsAsync()
            => IsOk(await SendCommand("restore-default-patterns"));
            
        public static async Task<bool> ClearAllBlockedIpsAsync()
        {
            // Opération lente (PowerShell + firewall) → timeout 60s
            await _ipcLock.WaitAsync();
            try
            {
                using var cts = new CancellationTokenSource(60000);
                string? json = await SendCommandInternal("clear-all-blocked", cts.Token);
                return IsOk(json);
            }
            catch { return false; }
            finally { _ipcLock.Release(); }
        }
            
        public static async Task<bool> MarkSafeAsync(string ip)
            => IsOk(await SendCommand($"mark-safe {ip}"));
            
        public static async Task<bool> SetManualSeverityAsync(string ip, string? severityOrAuto)
        {
            string sev = string.IsNullOrWhiteSpace(severityOrAuto) ? "auto" : severityOrAuto;
            string payload = EncodeB64Payload(new { ip, severity = sev });
            return IsOk(await SendCommand($"set-manual-severity-b64 {payload}"));
        }              

        public static async Task<bool> SetBlockedIpOriginAsync(string ip, string? originOrAuto)
        {
            string org = string.IsNullOrWhiteSpace(originOrAuto) ? "auto" : originOrAuto;
            string payload = EncodeB64Payload(new { ip, origin = org });
            return IsOk(await SendCommand($"set-blocked-ip-origin-b64 {payload}"));
        }

        /// <summary>
        /// Force l'origine d'une entrée d'historique ou d'audit. Distinct de la version
        /// « bloquée » : celle-ci ne connaît que les IP présentes dans le tableau des
        /// blocages, et échouait sur les entrées d'audit.
        /// </summary>
        public static async Task<bool> SetHistoryOriginAsync(string ip, string? originOrAuto)
        {
            string org = string.IsNullOrWhiteSpace(originOrAuto) ? "auto" : originOrAuto;
            string payload = EncodeB64Payload(new { ip, origin = org });
            return IsOk(await SendCommand($"set-history-origin-b64 {payload}"));
        }
        
        public static async Task<bool> SetWebConfig(bool enabled, int port, string username, string password)
        {
            string payload = EncodeB64Payload(new { enabled, port, username, password });
            return IsOk(await SendCommand($"set-web-config-b64 {payload}"));
        }

        public static async Task<bool> AddPatternAsync(string list, string value)
        {
            if (string.IsNullOrWhiteSpace(list) || string.IsNullOrWhiteSpace(value))
                return false;

            string payload = EncodeB64Payload(new { list, value });
            var result = await SendCommand($"add-pattern-b64 {payload}");
            return IsOk(result);
        }

        // ---------- Commandes avec résultat détaillé ----------

        public static async Task<bool> BlockIpAsync(string ip, string? source = null,
            string? message = null, string? details = null, string? severity = null,
            string? origin = null)
        {
            var result = await BlockIpWithResultAsync(ip, source, message, details, severity, origin);
            return result.Success;
        }

        public static async Task<(bool Success, string? Error)> BlockIpWithResultAsync(
            string ip, string? source = null, string? message = null,
            string? details = null, string? severity = null, string? origin = null)
        {
            // L'origine fait partie du blocage : sans elle, la ligne ajoutée au tableau
            // des IP bloquées afficherait « — » alors que l'intrusion l'indiquait.
            string payload = EncodeB64Payload(new { ip, source, message, details, severity, origin });
            string cmd = $"block-ip-b64 {payload}";
            string? json = await SendCommand(cmd, LONG_TIMEOUT_MS);

            if (string.IsNullOrWhiteSpace(json))
                return (false, "Service injoignable.");

            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;

                bool ok = root.TryGetProperty("blocked", out var b) && b.GetBoolean();
                string? err = root.TryGetProperty("message", out var m) ? m.GetString() : null;

                return (ok, err);
            }
            catch
            {
                return (false, "Erreur de lecture de la réponse IPC.");
            }
        }
        
        public static async Task<List<NetAlert>?> GetAuditHistory()
            => Deserialize<List<NetAlert>>(await SendCommand("get-audit"));

        public static async Task<bool> ClearAuditAsync()
            => IsOk(await SendCommand("clear-audit"));
            
        /// <summary>Export PDF. Sans sections, le rapport est complet.</summary>
    /// <summary>État du service de géolocalisation, pour la barre d état.</summary>
    public class GeoIpStatusDto
    {
        public bool enabled   { get; set; }
        public bool quota     { get; set; }
        public DateTime resumeAt { get; set; }
        public int cached     { get; set; }
    }

        public static async Task<GeoIpStatusDto?> GetGeoIpStatusAsync()
            => Deserialize<GeoIpStatusDto>(await SendCommand("get-geoip-status"));

        public static async Task<string?> ExportPdfAsync(string? sections = null)
            => await SendCommand(string.IsNullOrWhiteSpace(sections)
                ? "export-pdf"
                : "export-pdf " + sections);

        /// <summary>La fiche d'une adresse en PDF (Base64).</summary>
        public static async Task<string?> ExportFicheIpAsync(string ip)
            => await SendCommand("export-fiche-ip " + ip);
            
        // ---------- Statistiques (timeout long : GeoIP peut être lent au 1er appel) ----------
        public static async Task<GlobalStatsDto?> GetStatsAsync()
        {
            await _ipcLock.WaitAsync();
            try
            {
                using var cts = new CancellationTokenSource(15000);
                string? json = await SendCommandInternal("get-stats", cts.Token);
                return Deserialize<GlobalStatsDto>(json);
            }
            catch { return null; }
            finally { _ipcLock.Release(); }
        }
        
        public static async Task<List<NetPendingProcess>?> GetPendingProcesses()
            => Deserialize<List<NetPendingProcess>>(await SendCommand("get-pending-processes"));

        public static async Task<bool> WhitelistProcessAsync(string path)
        {
            var resp = await SendCommand("whitelist-process " + path, LONG_TIMEOUT_MS);
            return resp != null && resp.Contains("\"status\":\"ok\"");
        }

        /// <summary>
        /// Autorise un processus par son seul chemin : plus d'empreinte ni de
        /// signature vérifiées, donc plus de retour dans les examens après
        /// recompilation. Réversible depuis la liste blanche.
        /// </summary>
        public static async Task<bool> AllowProcessPathAsync(string path)
        {
            string? resp = await SendCommand("allow-process-path " + path, LONG_TIMEOUT_MS);
            return resp != null && resp.Contains("\"status\":\"ok\"");
        }

        public static async Task<(bool ok, string error)> BlockProcessWithResultAsync(string path)
        {
            string? json = await SendCommand("block-process " + path, LONG_TIMEOUT_MS);
            if (string.IsNullOrWhiteSpace(json))
                return (false, "Service injoignable.");

            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;

                bool ok = root.TryGetProperty("blocked", out var b) && b.GetBoolean();
                string? err = root.TryGetProperty("message", out var m) ? m.GetString() : null;

                return (ok, err ?? "");
            }
            catch
            {
                return (false, "Erreur de lecture de la réponse IPC.");
            }
        }

        public static async Task<bool> UnblockProcessAsync(string path)
        {
            var resp = await SendCommand("unblock-process " + path);
            return resp != null && resp.Contains("\"status\":\"ok\"");
        }
        
        public static async Task<bool> DismissPendingProcessAsync(string processPath)
        {
            try
            {
                // Utilise la méthode SendCommand existante
                var result = await SendCommand($"dismiss-pending {processPath}");
                
                // Vérifie la réponse JSON
                return result != null && result.Contains("\"dismissed\":true");
            }
            catch
            {
                return false;
            }
        }                                               
    }
}