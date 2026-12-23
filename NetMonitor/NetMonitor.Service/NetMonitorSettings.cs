using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Diagnostics;

namespace NetMonitor.Service
{
    /// <summary>
    /// Une entrée de la protection des ports : le port à fermer vu de l'extérieur,
    /// et le nom de domaine ou l'IP (ou la plage CIDR) qui reste autorisé.
    /// </summary>
    public sealed class PortGuardRule
    {
        public int    Port { get; set; }
        public string Hote { get; set; } = "";
    }

    public class NetMonitorSettings
    {
        private static readonly string ConfigFolder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "MCEMonitor"
        );

        private static readonly string ConfigPath = Path.Combine(ConfigFolder, "NetMonitor.config");

        /// <summary>Chemin du fichier de réglages, pour qui doit le supprimer.</summary>
        public static string CheminConfig => ConfigPath;
        private static readonly string WebConfigPath = Path.Combine(ConfigFolder, "NetMonitor.web.config");

        // ============================================================
        //  Détecteurs
        // ============================================================
        public int PortScanWindowSeconds            { get; set; } = 10;
        public int PortScanThreshold                { get; set; } = 20;
        public int BeaconWindowSeconds              { get; set; } = 300;
        public int BeaconMinHits                    { get; set; } = 6;
        public int  MicrosoftIpRangeRefreshHours    { get; set; } = 24;
        public double BeaconJitterTolerancePct      { get; set; } = 0.05;
        public bool EnableProcessTrust              { get; set; } = true;
        public bool AutoBlock                       { get; set; } = false;
        public bool AutoBlockCritical               { get; set; } = true;
        public bool AutoBlockWarning                { get; set; } = true;
        // Bloque les scanners connus (Shodan, Censys...) quand le mode AutoBlock
        // est actif. Ancien nom : AutoBlockSubnet, qui laissait croire à un
        // blocage de plages entières. La clé du fichier suit le renommage,
        // l'ancienne reste lue pour les configurations déjà écrites.
        public bool BlockKnownScanners              { get; set; } = false;

        // ============================================================
        //  Bilan périodique par e-mail (NetMonitor seul)
        //
        //  L'envoi était câblé à deux heures en dur. Il se règle désormais,
        //  et peut être coupé : les alertes restent dans l'historique, rien
        //  ne part plus. Le serveur SMTP, lui, se règle toujours dans
        //  MCEMonitor (email.config), commun à toute la suite.
        // ============================================================
        public bool EmailDigestEnabled              { get; set; } = true;
        public int  EmailDigestIntervalMinutes      { get; set; } = 120;
        public bool MicrosoftIpRangeEnabled         { get; set; } = true;
        
        // ============================================================
        //  Robots d'exploration (Google, Bing...)
        // ============================================================
        public bool   GoogleIpRangeEnabled          { get; set; } = true;
        public int    GoogleIpRangeRefreshHours     { get; set; } = 24;

        // Plages Amazon : servent à lever un faux positif des plages Microsoft-like,
        // où Amazon possède aussi des adresses (52.0.0.0/8).
        public bool   AwsIpRangeEnabled             { get; set; } = true;
        public int    AwsIpRangeRefreshHours        { get; set; } = 24;

        // Adresses des listes officielles. Modifiables depuis l interface, pour
        // suivre un changement d URL chez l éditeur sans recompiler.
        //
        // Microsoft publie un fichier dont le nom porte la date : laissée vide, la
        // page de téléchargement est lue pour trouver la dernière version.
        public string MicrosoftIpRangeUrl           { get; set; } = "";

        public string GoogleIpRangeUrlCommon        { get; set; } = "https://developers.google.com/crawling/ipranges/common-crawlers.json";
        public string GoogleIpRangeUrlSpecial       { get; set; } = "https://developers.google.com/crawling/ipranges/special-crawlers.json";
        public string GoogleIpRangeUrlUser          { get; set; } = "https://developers.google.com/crawling/ipranges/user-triggered-fetchers.json";

        public string AwsIpRangeUrl                 { get; set; } = "https://ip-ranges.amazonaws.com/ip-ranges.json";
        public bool   BlockBots                     { get; set; } = false;   // Robots officiels
        public bool   BlockCrawlers                 { get; set; } = true;    // Robots génériques

        // --- Pilote de capture (WinDivert) ---
        // Certains anti-cheats noyau refusent de tourner tant qu un pilote de capture
        // est chargé : Ricochet bloque Call of Duty. Ces exécutables suspendent la
        // capture le temps de leur exécution.
        public bool WinDivertEnabled { get; set; } = true;
        public string[] DriverConflictProcesses { get; set; } = new[] { "cod.exe" };

        // Patterns des robots génériques (Yandex, Baidu...)
        public string[] CrawlerPatterns { get; set; } = new[]
        {
            "yandex.com", "yandex.ru", "baidu.com", "bytespider",
            "semrush.com", "ahrefs.com", "mj12bot", "dotbot",
            "petalbot", "gptbot", "oai-searchbot", "ccbot",
            "infrawat.ch", "hydra"   // ← AJOUT
        };

        // ============================================================
        //  Serveur Web
        // ============================================================
        public bool WebEnabled                      { get; set; } = true;
        public int WebPort                          { get; set; } = PortMin;

        /// <summary>
        /// Plage autorisée du serveur web. Chaque module de la suite occupe la sienne
        /// (14000 pour NetMonitor) : la passerelle HTTPS les retrouve en balayant ces
        /// plages, sans connaître le port exact choisi.
        /// </summary>
        public const int PortMin = 14000;
        public const int PortMax = 14050;
        public string WebUsername                   { get; set; } = "admin";
        public string WebPassword                   { get; set; } = "changeme";

        // ============================================================
        //  OTP (One-Time Password) — vérification par email
        // ============================================================
        public bool OtpEnabled                      { get; set; } = false;
        public int  OtpSessionMinutes               { get; set; } = 15;
        public int  OtpCodeLength                   { get; set; } = 6;

        // ============================================================
        //  Recherche d'IP (lien externe vers un service d'analyse)
        // ============================================================
        public string IpLookupUrl                   { get; set; } = "https://www.abuseipdb.com/check/{ip}";

        // ============================================================
        //  Géolocalisation IP
        // ============================================================
        public bool GeoIpEnabled                    { get; set; } = true;
        public string GeoIpProvider                 { get; set; } = "https://ipwho.is/{ip}";
        public bool ReverseDnsEnabled               { get; set; } = true;

        // ============================================================
        //  Sévérité — patterns de classification (reverse DNS / ISP / Org)
        // ============================================================
        public string[] CriticalPatterns            { get; set; } = new[]
        {
            "bulsat.com", "serverastra.com", "axarnet.es"
        };

        public string[] ScannerPatterns { get; set; } = new[]
        {
            "shadowserver.org", "censys.io", "shodan.io", "onyphe.com",
            "binaryedge.io", "internet-measurement.com", "rapid7.com", "stretchoid.com"
        };

        public string[] SafePatterns { get; set; } = new[]
        {
            "microsoft.com", "google.com", "cloudflare.com"
            // ⚠ amazonaws.com / akamai.net / apple.com retirés :
            // n'importe qui peut créer une VM sur ces clouds, leur reverse DNS
            // matchait donc pour des attaquants → faux "Safe" sur IPs blacklistées.
        };

        public string[] WhitelistPatterns { get; set; } = Array.Empty<string>();
        public int SeverityVersion { get; set; } = 0;

        // ============================================================
        //  Protection des ports (pare-feu Windows)
        //  Une entrée par ligne : port = domaine ou IP.
        // ============================================================
        public List<PortGuardRule> PortGuardRules { get; set; } = new();

        // ============================================================
        //  Bruit / Faux positifs
        // ============================================================
        public int[] IgnoredRemotePorts     { get; set; } = { 53, 123 };
        public string[] IgnoredNetworks     { get; set; } = new[] { "127.0.0.0/8", "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16" };
        public bool DisableFilters          { get; set; } = false;
        public int[] SuspiciousRemotePorts  { get; set; } = { 4444, 1337, 31337, 6667, 3389 };
        public int BlacklistLevel           { get; set; } = 3;
        public DateTime BlacklistLastUpdate { get; set; } = DateTime.MinValue;

        // ============================================================
        //  Chargement
        // ============================================================
        /// <summary>
        /// « 3306=maison.ddns.net;8089=203.0.113.7 » → liste de règles. Toute entrée
        /// invalide (port hors 1-65535, hôte vide) est ignorée silencieusement.
        /// </summary>
        private static List<PortGuardRule> ParsePortGuardRules(string value)
        {
            var liste = new List<PortGuardRule>();

            foreach (var morceau in value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                int sep = morceau.IndexOf('=');
                if (sep <= 0) continue;

                if (!int.TryParse(morceau[..sep].Trim(), out int port)) continue;
                string hote = morceau[(sep + 1)..].Trim();

                if (port < 1 || port > 65535 || hote.Length == 0) continue;
                liste.Add(new PortGuardRule { Port = port, Hote = hote });
            }

            return liste;
        }

        private static string FormatPortGuardRules(List<PortGuardRule>? regles)
            => regles == null
                ? ""
                : string.Join(";", regles
                    .Where(r => r.Port >= 1 && r.Port <= 65535 && !string.IsNullOrWhiteSpace(r.Hote))
                    .Select(r => $"{r.Port}={r.Hote.Trim()}"));

        public static NetMonitorSettings Load()
        {
            var settings = new NetMonitorSettings();

            try
            {
                if (File.Exists(ConfigPath))
                {
                    // La clé renommée BlockKnownScanners prime sur l'ancienne
                    // AutoBlockSubnet, quel que soit l'ordre des lignes du fichier.
                    bool blockKnownScannersVu = false;

                    foreach (var line in File.ReadAllLines(ConfigPath))
                    {
                        if (string.IsNullOrWhiteSpace(line) || line.StartsWith("#")) continue;
                        var parts = line.Split('=', 2);
                        if (parts.Length != 2) continue;

                        string key = parts[0].Trim();
                        string value = parts[1].Trim();

                        switch (key)
                        {
                            case "PortScanWindowSeconds"        : if (int.TryParse(value, out int psw)) settings.PortScanWindowSeconds = psw; break;
                            case "PortScanThreshold"            : if (int.TryParse(value, out int pst)) settings.PortScanThreshold = pst; break;
                            case "BeaconWindowSeconds"          : if (int.TryParse(value, out int bw)) settings.BeaconWindowSeconds = bw; break;
                            case "BeaconMinHits"                : if (int.TryParse(value, out int bh)) settings.BeaconMinHits = bh; break;
                            case "BeaconJitterTolerancePct"     : if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double bj)) settings.BeaconJitterTolerancePct = bj; break;
                            case "DisableFilters"               : if (bool.TryParse(value, out bool df)) settings.DisableFilters = df; break;
                            case "SuspiciousRemotePorts"        : if (value.Contains(',')) { var ports = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries); if (ports.Length > 0) settings.SuspiciousRemotePorts = Array.ConvertAll(ports, int.Parse); } break;
                            case "BlacklistLevel"               : if (int.TryParse(value, out int bl)) settings.BlacklistLevel = bl; break;
                            case "BlacklistLastUpdate"          : if (DateTime.TryParse(value, out DateTime blu)) settings.BlacklistLastUpdate = blu; break;
                            case "IpLookupUrl"                  : if (!string.IsNullOrWhiteSpace(value)) settings.IpLookupUrl = value; break;
                            case "GeoIpEnabled"                 : if (bool.TryParse(value, out bool gi)) settings.GeoIpEnabled = gi; break;
                            case "GeoIpProvider"                : if (!string.IsNullOrWhiteSpace(value)) settings.GeoIpProvider = value; break;
                            case "ReverseDnsEnabled"            : if (bool.TryParse(value, out bool rd)) settings.ReverseDnsEnabled = rd; break;
                            case "EnableProcessTrust"           : if (bool.TryParse(value, out bool ept)) settings.EnableProcessTrust = ept; break;
                            case "IgnoredNetworks"              : settings.IgnoredNetworks = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries); break;
                            case "TrustedScannerPatterns":
                            case "ScannerPatterns":
                                var patterns = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                                if (patterns.Length > 0) settings.ScannerPatterns = patterns;
                                break;
                            case "CriticalPatterns"             : settings.CriticalPatterns = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries); break;
                            case "SafePatterns"                 : settings.SafePatterns = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries); break;
                            case "WhitelistPatterns"            : settings.WhitelistPatterns = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries); break;
                            case "SeverityVersion"              : if (int.TryParse(value, out int sv)) settings.SeverityVersion = sv; break;
                            case "AutoBlock"                    : if (bool.TryParse(value, out bool ab)) settings.AutoBlock = ab; break;
                            case "AutoBlockCritical"            : if (bool.TryParse(value, out bool abc)) settings.AutoBlockCritical = abc; break;
                            case "AutoBlockWarning"             : if (bool.TryParse(value, out bool abw)) settings.AutoBlockWarning = abw; break;
                            case "BlockKnownScanners"           : if (bool.TryParse(value, out bool bks)) { settings.BlockKnownScanners = bks; blockKnownScannersVu = true; } break;
                            case "EmailDigestEnabled"           : if (bool.TryParse(value, out bool ede)) settings.EmailDigestEnabled = ede; break;
                            case "EmailDigestIntervalMinutes"   : if (int.TryParse(value, out int edi)) settings.EmailDigestIntervalMinutes = edi; break;
                            case "AutoBlockSubnet"              : if (!blockKnownScannersVu && bool.TryParse(value, out bool abs)) settings.BlockKnownScanners = abs; break;
                            case "MicrosoftIpRangeEnabled"      : if (bool.TryParse(value, out bool mire)) settings.MicrosoftIpRangeEnabled = mire; break;
                            case "MicrosoftIpRangeRefreshHours" : if (int.TryParse(value, out int mirr)) settings.MicrosoftIpRangeRefreshHours = mirr; break;
                            case "GoogleIpRangeEnabled"         : if (bool.TryParse(value, out bool gire)) settings.GoogleIpRangeEnabled = gire; break;
                            case "GoogleIpRangeRefreshHours"    : if (int.TryParse(value, out int girr)) settings.GoogleIpRangeRefreshHours = girr; break;
                            case "AwsIpRangeEnabled"            : if (bool.TryParse(value, out bool aire)) settings.AwsIpRangeEnabled = aire; break;
                            case "AwsIpRangeRefreshHours"       : if (int.TryParse(value, out int airr)) settings.AwsIpRangeRefreshHours = airr; break;
                            case "MicrosoftIpRangeUrl"          : settings.MicrosoftIpRangeUrl = value; break;
                            case "GoogleIpRangeUrlCommon"       : if (value.Length > 0) settings.GoogleIpRangeUrlCommon = value; break;
                            case "GoogleIpRangeUrlSpecial"      : if (value.Length > 0) settings.GoogleIpRangeUrlSpecial = value; break;
                            case "GoogleIpRangeUrlUser"         : if (value.Length > 0) settings.GoogleIpRangeUrlUser = value; break;
                            case "AwsIpRangeUrl"                : if (value.Length > 0) settings.AwsIpRangeUrl = value; break;
                            case "BlockBots"                    : if (bool.TryParse(value, out bool bb)) settings.BlockBots = bb; break;
                            case "BlockCrawlers"                : if (bool.TryParse(value, out bool bc)) settings.BlockCrawlers = bc; break;
                            case "CrawlerPatterns"              : settings.CrawlerPatterns = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries); break;                            
                            case "WinDivertEnabled"             : if (bool.TryParse(value, out bool wde)) settings.WinDivertEnabled = wde; break;
                            case "DriverConflictProcesses"      : settings.DriverConflictProcesses = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries); break;
                            case "PortGuardRules"               : settings.PortGuardRules = ParsePortGuardRules(value); break;
                        }
                    }
                }

                if (File.Exists(WebConfigPath))
                {
                    foreach (var line in File.ReadAllLines(WebConfigPath))
                    {
                        if (string.IsNullOrWhiteSpace(line) || line.StartsWith("#")) continue;
                        var parts = line.Split('=', 2);
                        if (parts.Length != 2) continue;

                        string key = parts[0].Trim();
                        string value = parts[1].Trim();

                        switch (key)
                        {
                            case "WebEnabled"        : if (bool.TryParse(value, out bool we)) settings.WebEnabled = we; break;
                            case "WebPort"           : if (int.TryParse(value, out int wp)) settings.WebPort = wp; break;
                            case "WebUsername"       : settings.WebUsername = value; break;
                            case "WebPassword"       : settings.WebPassword = value; break;
                            case "OtpEnabled"        : if (bool.TryParse(value, out bool oe)) settings.OtpEnabled = oe; break;
                            case "OtpSessionMinutes" : if (int.TryParse(value, out int osm)) settings.OtpSessionMinutes = osm; break;
                            case "OtpCodeLength"     : if (int.TryParse(value, out int ocl)) settings.OtpCodeLength = ocl; break;
                        }
                    }
                    // Une valeur hors plage vient d un fichier modifié à la main ou
                    // d une installation antérieure : on la ramène au défaut.
                    if (settings.WebPort < PortMin || settings.WebPort > PortMax)
                    {
                        CoreLog.Write($"[WEB] Port {settings.WebPort} hors plage {PortMin}-{PortMax} : ramené à {PortMin}.");
                        settings.WebPort = PortMin;
                        settings.SaveWeb();
                    }
                }
                else
                {
                    settings.SaveWeb();
                }
            }
            catch (Exception ex)
            {
                CoreLog.Write("Erreur Load NetMonitorSettings : " + ex.Message);
            }

            return settings;
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(ConfigFolder);
                var lines = new[]
                {
                    "# ============================================================",
                    "# NetMonitor.config",
                    "# Configuration du service NetMonitor (Détecteurs)",
                    "# ============================================================",
                    "",
                    "# --- Détecteur : Scan de ports ---",
                    $"PortScanWindowSeconds={PortScanWindowSeconds}",
                    $"PortScanThreshold={PortScanThreshold}",
                    "",
                    "# --- Détecteur : Beaconing ---",
                    $"BeaconWindowSeconds={BeaconWindowSeconds}",
                    $"BeaconMinHits={BeaconMinHits}",
                    $"BeaconJitterTolerancePct={BeaconJitterTolerancePct.ToString(CultureInfo.InvariantCulture)}",
                    "",
                    "# --- Réseaux ignorés ---",
                    $"IgnoredNetworks={string.Join(",", IgnoredNetworks)}",
                    "",
                    "# --- Mode Debug ---",
                    $"DisableFilters={DisableFilters.ToString().ToLower()}",
                    "",
                    "# --- Détecteurs de périmètre ---",
                    $"SuspiciousRemotePorts={string.Join(",", SuspiciousRemotePorts)}",
                    "",
                    "# --- Threat Intelligence ---",
                    $"BlacklistLevel={BlacklistLevel}",
                    $"BlacklistLastUpdate={BlacklistLastUpdate:O}",
                    "",
                    "# --- Recherche d'IP (lien externe) ---",
                    $"IpLookupUrl={IpLookupUrl}",
                    "",
                    "# --- Géolocalisation IP ---",
                    $"GeoIpEnabled={GeoIpEnabled.ToString().ToLower()}",
                    $"GeoIpProvider={GeoIpProvider}",
                    $"ReverseDnsEnabled={ReverseDnsEnabled.ToString().ToLower()}",
                    "",
                    "# ============================================================",
                    "#  Sévérité — patterns de classification (reverse DNS / ISP / Org)",
                    "# ============================================================",
                    "# Vraiment malveillants (rouge)",
                    $"CriticalPatterns={string.Join(",", CriticalPatterns)}",
                    "",
                    "# Scanners de recherche connus (vert moyen)",
                    $"ScannerPatterns={JoinOrFallback(ScannerPatterns, DefaultScannerPatterns)}",
                    "",
                    "# Domaines légitimes connus (vert clair)",
                    $"SafePatterns={string.Join(",", SafePatterns)}",
                    "",
                    "# Whitelist utilisateur (vert foncé) — vide par défaut",
                    $"WhitelistPatterns={string.Join(",", WhitelistPatterns)}",
                    "",
                    "# Version de la logique de sévérité (0 = legacy, 2 = SeverityScorer)",
                    $"SeverityVersion={SeverityVersion}",
                    "",
                    "# --- Whitelist de processus (chemin + hash + signature) ---",
                    $"EnableProcessTrust={EnableProcessTrust.ToString().ToLower()}",
                    "",
                    $"AutoBlock={AutoBlock.ToString().ToLower()}",
                    $"AutoBlockCritical={AutoBlockCritical.ToString().ToLower()}",
                    $"AutoBlockWarning={AutoBlockWarning.ToString().ToLower()}",
                    $"BlockKnownScanners={BlockKnownScanners.ToString().ToLower()}",

                    "# --- Bilan par e-mail ---",
                    $"EmailDigestEnabled={EmailDigestEnabled.ToString().ToLower()}",
                    $"EmailDigestIntervalMinutes={EmailDigestIntervalMinutes}",
                    "",
                    "# --- Robots d'exploration (Google, Bing...) ---",
                    $"GoogleIpRangeEnabled={GoogleIpRangeEnabled.ToString().ToLower()}",
                    $"GoogleIpRangeRefreshHours={GoogleIpRangeRefreshHours}",
                    $"BlockBots={BlockBots.ToString().ToLower()}",
                    $"BlockCrawlers={BlockCrawlers.ToString().ToLower()}",
                    $"CrawlerPatterns={string.Join(",", CrawlerPatterns)}",

                    "# --- Pilote de capture (WinDivert) ---",
                    "# Desactive le pilote tant que ces executables tournent (anti-cheats).",
                    $"WinDivertEnabled={WinDivertEnabled.ToString().ToLower()}",
                    $"DriverConflictProcesses={string.Join(",", DriverConflictProcesses)}",

                    "# --- Protection des ports (pare-feu) ---",
                    "# port=domaine ou IP, separes par ; - vide = aucune regle.",
                    $"PortGuardRules={FormatPortGuardRules(PortGuardRules)}",
                    "",
                    "# --- Fichier Microsoft IP Ranges ---",
                    $"MicrosoftIpRangeEnabled={MicrosoftIpRangeEnabled.ToString().ToLower()}",
                    "# --- Adresses des listes officielles (vide = automatique pour Microsoft) ---",
                    $"MicrosoftIpRangeUrl={MicrosoftIpRangeUrl}",
                    $"GoogleIpRangeUrlCommon={GoogleIpRangeUrlCommon}",
                    $"GoogleIpRangeUrlSpecial={GoogleIpRangeUrlSpecial}",
                    $"GoogleIpRangeUrlUser={GoogleIpRangeUrlUser}",
                    $"AwsIpRangeUrl={AwsIpRangeUrl}",
                    $"MicrosoftIpRangeRefreshHours={MicrosoftIpRangeRefreshHours}",
                };
                File.WriteAllLines(ConfigPath, lines);
            }
            catch (Exception ex) { CoreLog.Write("Erreur Save NetMonitorSettings : " + ex.Message); }
        }

        public void SaveWeb()
        {
            try
            {
                Directory.CreateDirectory(ConfigFolder);
                var lines = new[]
                {
                    "# ============================================================",
                    "# NetMonitor.web.config",
                    "# Configuration du serveur Web de NetMonitor",
                    "# ============================================================",
                    "",
                    $"WebEnabled={WebEnabled.ToString().ToLower()}",
                    $"WebPort={WebPort}",
                    $"WebUsername={WebUsername}",
                    $"WebPassword={WebPassword}",
                    "",
                    "# ============================================================",
                    "# OTP (One-Time Password) — vérification par email",
                    "# ============================================================",
                    $"OtpEnabled={OtpEnabled.ToString().ToLower()}",
                    $"OtpSessionMinutes={OtpSessionMinutes}",
                    $"OtpCodeLength={OtpCodeLength}"
                };
                File.WriteAllLines(WebConfigPath, lines);
            }
            catch (Exception ex) { CoreLog.Write("Erreur SaveWeb NetMonitorSettings : " + ex.Message); }
        }

        /// <summary>
        /// Remet tous les réglages à leurs valeurs d'usine, sauf le serveur web.
        ///
        /// Reload() seul ne suffit pas : il n'applique que les clés présentes dans
        /// le fichier. Fichier supprimé, il ne change rien — puis Save() réécrit les
        /// anciennes valeurs. On écrit donc d'abord un fichier d'usine, puis on le
        /// relit : chaque champ est repris, un par un.
        /// </summary>
        public void RestaurerDefauts()
        {
            try
            {
                if (File.Exists(ConfigPath))
                    File.Delete(ConfigPath);
            }
            catch { /* le Save() ci-dessous réécrira de toute façon */ }

            new NetMonitorSettings().Save();
            Reload();
        }

        public void Reload()
        {
            try
            {
                if (File.Exists(ConfigPath))
                {
                    // Idem : la nouvelle clé l'emporte sur l'ancienne.
                    bool blockKnownScannersVu2 = false;

                    foreach (var line in File.ReadAllLines(ConfigPath))
                    {
                        if (string.IsNullOrWhiteSpace(line) || line.StartsWith("#")) continue;
                        var parts = line.Split('=', 2);
                        if (parts.Length != 2) continue;
                        string key = parts[0].Trim();
                        string value = parts[1].Trim();

                        switch (key)
                        {
                            case "PortScanWindowSeconds"        : if (int.TryParse(value, out int psw)) PortScanWindowSeconds = psw; break;
                            case "PortScanThreshold"            : if (int.TryParse(value, out int pst)) PortScanThreshold = pst; break;
                            case "BeaconWindowSeconds"          : if (int.TryParse(value, out int bw)) BeaconWindowSeconds = bw; break;
                            case "BeaconMinHits"                : if (int.TryParse(value, out int bh)) BeaconMinHits = bh; break;
                            case "BeaconJitterTolerancePct"     : if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double bj)) BeaconJitterTolerancePct = bj; break;
                            case "SeverityVersion"              : if (int.TryParse(value, out int sv)) SeverityVersion = sv; break;
                            case "AutoBlock"                    : if (bool.TryParse(value, out bool ab)) AutoBlock = ab; break;
                            case "AutoBlockCritical"            : if (bool.TryParse(value, out bool abc)) AutoBlockCritical = abc; break;
                            case "AutoBlockWarning"             : if (bool.TryParse(value, out bool abw)) AutoBlockWarning = abw; break;
                            case "BlockKnownScanners"           : if (bool.TryParse(value, out bool bks2)) { BlockKnownScanners = bks2; blockKnownScannersVu2 = true; } break;
                            case "EmailDigestEnabled"           : if (bool.TryParse(value, out bool ede2)) EmailDigestEnabled = ede2; break;
                            case "EmailDigestIntervalMinutes"   : if (int.TryParse(value, out int edi2)) EmailDigestIntervalMinutes = Math.Max(1, edi2); break;
                            case "AutoBlockSubnet"              : if (!blockKnownScannersVu2 && bool.TryParse(value, out bool abs2)) BlockKnownScanners = abs2; break;
                            case "MicrosoftIpRangeEnabled"      : if (bool.TryParse(value, out bool mire2)) MicrosoftIpRangeEnabled = mire2; break;
                            case "MicrosoftIpRangeRefreshHours" : if (int.TryParse(value, out int mirr2)) MicrosoftIpRangeRefreshHours = mirr2; break;
                            case "GoogleIpRangeEnabled"         : if (bool.TryParse(value, out bool gire3)) GoogleIpRangeEnabled = gire3; break;
                            case "GoogleIpRangeRefreshHours"    : if (int.TryParse(value, out int girr3)) GoogleIpRangeRefreshHours = girr3; break;
                            case "MicrosoftIpRangeUrl"          : MicrosoftIpRangeUrl = value; break;
                            case "GoogleIpRangeUrlCommon"       : if (value.Length > 0) GoogleIpRangeUrlCommon = value; break;
                            case "GoogleIpRangeUrlSpecial"      : if (value.Length > 0) GoogleIpRangeUrlSpecial = value; break;
                            case "GoogleIpRangeUrlUser"         : if (value.Length > 0) GoogleIpRangeUrlUser = value; break;
                            case "AwsIpRangeUrl"                : if (value.Length > 0) AwsIpRangeUrl = value; break;
                            case "BlockBots"                    : if (bool.TryParse(value, out bool bb3)) BlockBots = bb3; break;
                            case "BlockCrawlers"                : if (bool.TryParse(value, out bool bc3)) BlockCrawlers = bc3; break;
                            case "CrawlerPatterns"              : CrawlerPatterns = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries); break;                            
                            case "WinDivertEnabled"             : if (bool.TryParse(value, out bool wde2)) WinDivertEnabled = wde2; break;
                            case "DriverConflictProcesses"      : DriverConflictProcesses = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries); break;
                            case "PortGuardRules"               : PortGuardRules = ParsePortGuardRules(value); break;
                            case "IgnoredNetworks"              : IgnoredNetworks = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries); break;
                            case "DisableFilters"               : if (bool.TryParse(value, out bool df)) DisableFilters = df; break;
                            case "SuspiciousRemotePorts"        : if (value.Contains(',')) { var ports = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries); if (ports.Length > 0) SuspiciousRemotePorts = Array.ConvertAll(ports, int.Parse); } break;
                            case "BlacklistLevel"               : if (int.TryParse(value, out int bl)) BlacklistLevel = bl; break;
                            case "BlacklistLastUpdate"          : if (DateTime.TryParse(value, out DateTime blu)) BlacklistLastUpdate = blu; break;
                            case "IpLookupUrl"                  : if (!string.IsNullOrWhiteSpace(value)) IpLookupUrl = value; break;
                            case "GeoIpEnabled"                 : if (bool.TryParse(value, out bool gi)) GeoIpEnabled = gi; break;
                            case "GeoIpProvider"                : if (!string.IsNullOrWhiteSpace(value)) GeoIpProvider = value; break;
                            case "ReverseDnsEnabled"            : if (bool.TryParse(value, out bool rd)) ReverseDnsEnabled = rd; break;
                            case "TrustedScannerPatterns":
                            case "ScannerPatterns":
                                var patterns = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                                if (patterns.Length > 0) ScannerPatterns = patterns;
                                break;
                            case "CriticalPatterns"             : CriticalPatterns = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries); break;
                            case "SafePatterns"                 : SafePatterns = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries); break;
                            case "WhitelistPatterns"            : WhitelistPatterns = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries); break;
                        }
                    }
                }

                if (File.Exists(WebConfigPath))
                {
                    foreach (var line in File.ReadAllLines(WebConfigPath))
                    {
                        if (string.IsNullOrWhiteSpace(line) || line.StartsWith("#")) continue;
                        var parts = line.Split('=', 2);
                        if (parts.Length != 2) continue;
                        string key = parts[0].Trim();
                        string value = parts[1].Trim();

                        switch (key)
                        {
                            case "WebEnabled"        : if (bool.TryParse(value, out bool we)) WebEnabled = we; break;
                            case "WebPort"           : if (int.TryParse(value, out int wp)) WebPort = wp; break;
                            case "WebUsername"       : WebUsername = value; break;
                            case "WebPassword"       : WebPassword = value; break;
                            case "OtpEnabled"        : if (bool.TryParse(value, out bool oe)) OtpEnabled = oe; break;
                            case "OtpSessionMinutes" : if (int.TryParse(value, out int osm)) OtpSessionMinutes = osm; break;
                            case "OtpCodeLength"     : if (int.TryParse(value, out int ocl)) OtpCodeLength = ocl; break;
                        }
                    }
                }

                EnsureWebConfigProtected();
                CoreLog.Write("Config NetMonitor rechargée à chaud");
            }
            catch (Exception ex) { CoreLog.Write("Erreur Reload NetMonitorSettings : " + ex.Message); }
        }

        /// <summary>
        /// Ajoute un pattern à une des listes de classification, puis sauvegarde.
        /// Liste = "safe", "critical", "scanner", "crawler" ou "whitelist".
        /// </summary>
        public bool AddPattern(string list, string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return false;
            value = value.Trim();

            switch (list.Trim().ToLowerInvariant())
            {
                case "safe":
                    if (!SafePatterns.Any(p => string.Equals(p, value, StringComparison.OrdinalIgnoreCase)))
                        SafePatterns = SafePatterns.Append(value).ToArray();
                    break;
                case "critical":
                    if (!CriticalPatterns.Any(p => string.Equals(p, value, StringComparison.OrdinalIgnoreCase)))
                        CriticalPatterns = CriticalPatterns.Append(value).ToArray();
                    break;
                case "scanner":
                    if (!ScannerPatterns.Any(p => string.Equals(p, value, StringComparison.OrdinalIgnoreCase)))
                        ScannerPatterns = ScannerPatterns.Append(value).ToArray();
                    break;
                case "crawler":
                    if (!CrawlerPatterns.Any(p => string.Equals(p, value, StringComparison.OrdinalIgnoreCase)))
                        CrawlerPatterns = CrawlerPatterns.Append(value).ToArray();
                    break;
                case "whitelist":
                    if (!WhitelistPatterns.Any(p => string.Equals(p, value, StringComparison.OrdinalIgnoreCase)))
                        WhitelistPatterns = WhitelistPatterns.Append(value).ToArray();
                    break;
                default:
                    return false;
            }

            Save();
            CoreLog.Info($"[PATTERN] '{value}' ajouté à la liste '{list}'");
            return true;
        }

        /// <summary>
        /// Restaure toutes les listes de patterns à leurs valeurs par défaut.
        /// </summary>
        public void RestoreDefaultPatterns()
        {
            SafePatterns = new[]
            {
                "microsoft.com", "google.com", "cloudflare.com"
            };

            CriticalPatterns = new[]
            {
                "bulsat.com", "serverastra.com", "axarnet.es"
            };

            ScannerPatterns = new[]
            {
                "shadowserver.org", "censys.io", "shodan.io", "onyphe.com",
                "binaryedge.io", "internet-measurement.com", "rapid7.com", "stretchoid.com"
            };

            CrawlerPatterns = new[]
            {
                "yandex.com", "yandex.ru", "baidu.com", "bytespider",
                "semrush.com", "ahrefs.com", "mj12bot", "dotbot",
                "petalbot", "gptbot", "oai-searchbot", "ccbot",
                "infrawat.ch", "hydra"
            };

            WhitelistPatterns = Array.Empty<string>();

            IgnoredNetworks = new[] { "127.0.0.0/8", "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16" };

            Save();
            CoreLog.Info("[RESTORE] Listes de patterns restaurées aux valeurs par défaut");
        }

        private static void EnsureWebConfigProtected()
        {
            if (!File.Exists(WebConfigPath)) return;

            try
            {
                var takeownPsi = new ProcessStartInfo("takeown",
                    $"/f \"{WebConfigPath}\" /a")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };

                using (var p = Process.Start(takeownPsi))
                {
                    if (p != null)
                    {
                        var takeownOut = p.StandardOutput.ReadToEndAsync();
                        var takeownErr = p.StandardError.ReadToEndAsync();
                        if (p.WaitForExit(3000)) { _ = takeownOut.Result; _ = takeownErr.Result; }
                    }
                }

                var icaclsPsi = new ProcessStartInfo("icacls",
                    $"\"{WebConfigPath}\" /inheritance:r " +
                    $"/grant \"*S-1-5-18:(F)\" " +
                    $"/grant \"*S-1-5-32-544:(F)\" " +
                    $"/grant \"*S-1-5-32-545:(R)\"")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };

                using var p2 = Process.Start(icaclsPsi);
                if (p2 == null) return;

                var outTask = p2.StandardOutput.ReadToEndAsync();
                var errTask = p2.StandardError.ReadToEndAsync();

                if (!p2.WaitForExit(5000))
                {
                    try { p2.Kill(true); } catch { }
                    CoreLog.Write($"[PROTECT] {Path.GetFileName(WebConfigPath)} : timeout (5s)");
                    return;
                }

                if (p2.ExitCode == 0)
                    CoreLog.Write($"[PROTECT] {Path.GetFileName(WebConfigPath)} protégé en lecture seule");
                else
                    CoreLog.Write($"[PROTECT] {Path.GetFileName(WebConfigPath)} : échec (code {p2.ExitCode}) — {errTask.Result}");
            }
            catch (Exception ex)
            {
                CoreLog.Write($"[PROTECT] Erreur : {ex.Message}");
            }
        }

        private static string JoinOrFallback(string[] values, string[] fallback)
            => string.Join(",", values.Length > 0 ? values : fallback);

        private static readonly string[] DefaultScannerPatterns = new[]
        {
            "shadowserver.org", "censys.io", "shodan.io", "onyphe.com",
            "binaryedge.io", "internet-measurement.com", "rapid7.com", "stretchoid.com"
        };
    }
}