using System;
using System.Globalization;
using System.IO;
using System.Threading;
using MCEMonitor.Languages;
using NetMonitor.Service;
using NetMonitor.Service.Web;

namespace NetMonitor.Service
{
    internal static class Program
    {
        private static Mutex?              _mutex;                       
        private static NetMonitorEngine    _engine        = null!;       
        private static ServiceIpcServer?   _ipc;                         
        private static MiniHttpServer?     _webServer;
        private static Timer?              _otpPurgeTimer;                  

        /// <summary>
        /// Nettoie un éventuel service WinDivert orphelin avant le démarrage du moteur.
        /// Corrige l'erreur 1058 sur les machines où une clé de registre
        /// "Start=4" (DISABLED) est restée après une désinstallation incomplète.
        /// </summary>
        private static void EnsureWinDivertClean()
        {
            try
            {
                // -- 1. Vérifier si la clé de registre existe encore --
                bool serviceExists = false;
                try
                {
                    using var regKey = Microsoft.Win32.Registry.LocalMachine
                        .OpenSubKey(@"SYSTEM\CurrentControlSet\Services\WinDivert");

                    serviceExists = regKey != null;
                }
                catch { /* ignore */ }

                if (!serviceExists)
                {
                    CoreLog.Write("[WINDIVERT] Aucun service orphelin détecté");
                    return;
                }

                CoreLog.Write("[WINDIVERT] Service orphelin détecté ? nettoyage");

                // -- 2. Tenter sc delete (ignorera l'erreur si déjà supprimé) --
                try
                {
                    var psi = new System.Diagnostics.ProcessStartInfo("sc", "delete WinDivert")
                    {
                        CreateNoWindow = true,
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true
                    };
                    using var proc = System.Diagnostics.Process.Start(psi);
                    proc?.WaitForExit(3000);
                }
                catch { /* ignore */ }

                // -- 3. Attendre que Windows finalise (crucial) --
                Thread.Sleep(1500);

                // -- 4. Vérifier que la clé a bien disparu --
                try
                {
                    using var regKey = Microsoft.Win32.Registry.LocalMachine
                        .OpenSubKey(@"SYSTEM\CurrentControlSet\Services\WinDivert");

                    if (regKey != null)
                    {
                        // La clé existe toujours ? suppression directe en dernier recours
                        CoreLog.Write("[WINDIVERT] Clé de registre persistante ? suppression directe");
                        Microsoft.Win32.Registry.LocalMachine.DeleteSubKeyTree(
                            @"SYSTEM\CurrentControlSet\Services\WinDivert",
                            throwOnMissingSubKey: false);
                        Thread.Sleep(500);
                    }

                    CoreLog.Write("[WINDIVERT] Nettoyage terminé");
                }
                catch (Exception ex)
                {
                    CoreLog.Write("[WINDIVERT] Erreur suppression registre : " + ex.Message);
                }
            }
            catch (Exception ex)
            {
                CoreLog.Write("[WINDIVERT] Erreur EnsureWinDivertClean : " + ex.Message);
            }
        }
        
        static void Main(string[] args)
        {
            bool createdNew;
            _mutex = new Mutex(true, "Global\\MCEMonitor_NetMonitor", out createdNew);

            if (!createdNew)
            {
                CoreLog.Write("NetMonitor.Service déja en cours. Sortie.");
                return;
            }

            // --------------------------------------------------------
            //  Cleanup à l'arrêt du process (Environment.Exit, sc stop,
            //  Ctrl+C, arrêt normal du wrapper…).
            //  ? ProcessExit a un timeout court (~2s) : ne pas y faire
            //    d'opération longue. Chaque Stop() doit être rapide.
            // --------------------------------------------------------
            AppDomain.CurrentDomain.ProcessExit += (_, _) =>
            {
                CoreLog.Write("=== Arrêt du service : cleanup en cours ===");
                try { _engine?.Stop(); } catch (Exception ex) { CoreLog.Error($"Stop engine : {ex.Message}"); }
                try { _ipc?.Stop(); } catch (Exception ex) { CoreLog.Error($"Stop IPC : {ex.Message}"); }
                try { _webServer?.Stop(); } catch (Exception ex) { CoreLog.Error($"Stop web : {ex.Message}"); }
                try { _otpPurgeTimer?.Dispose(); } catch { }
                CoreLog.Write("=== Nettoyage terminé ===");
            };

            NetMonitor.Service.Web.PeerStatusService.StartBackgroundRefresh("NetMonitor");
            
            // ============================================================
            //  LANGUE
            // ============================================================
            string? selectedLang = null;  

            for (int i = 0; i < args.Length - 1; i++)
            {
                if (args[i].Equals("-lang", StringComparison.OrdinalIgnoreCase))
                {
                    selectedLang = args[i + 1];
                    break;
                }
            }

            if (string.IsNullOrEmpty(selectedLang))
            {
                string cfgPath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                    "MCEMonitor",
                    "language.config"
                );

                if (File.Exists(cfgPath))
                    selectedLang = File.ReadAllText(cfgPath).Trim();
            }

            if (string.IsNullOrEmpty(selectedLang))
                selectedLang = "fr-FR";

            Thread.CurrentThread.CurrentUICulture = new CultureInfo(selectedLang);
            Thread.CurrentThread.CurrentCulture = new CultureInfo(selectedLang);
            LanguageManager.Load(selectedLang);

            // ============================================================
            //  Logs
            // ============================================================
            CoreLog.Clear();
            CoreLog.Write($"=== NetMonitor.Service démarré (langue = {selectedLang}) ===");

            // ============================================================
            //  Configuration
            // ============================================================
            var settings = NetMonitorSettings.Load();
            CoreLog.Write($"Config : PortScan seuil={settings.PortScanThreshold}, Beaconing fenêtre={settings.BeaconWindowSeconds}s");

            // ============================================================
            //  Moteur : l'ordre compte, et le voici
            //
            //  1. les fichiers d'etat (IP bloquees, tentatives, historique, audit)
            //  2. le nettoyage WinDivert
            //  3. Start(), qui charge les plages Microsoft / Google / Amazon
            //  4. l'examen des alertes restaurees, qui a besoin des plages
            //
            //  Juger avant Start(), c'est juger sans les listes : une IP Microsoft
            //  officielle y passerait pour une inconnue, et se ferait bloquer. C'est
            //  arrive, et c'est pourquoi ExaminerActives refuse de tourner trop tot.
            // ============================================================
            _engine = new NetMonitorEngine(settings);
            _engine.LoadBlockedIps();
            _engine.LoadBlockedIpRetries();
            _engine.LoadHistory();
            _engine.LoadAudit();

            EnsureWinDivertClean();

            _engine.Start();

            // 4. Les alertes de moins de 24 h que rien n'avait jugees : les blanchies
            //    quittent les actives, les bloquables sont bloquees, et celles dont
            //    l'identite reste inconnue passent par la decision differee.
            _engine.ExaminerActives();

            CoreLog.Write($"Scanners whitelistés : {string.Join(", ", settings.ScannerPatterns)}");
            
            // ============================================================
            //  IPC
            // ============================================================
            _ipc = new ServiceIpcServer(_engine, settings);
            _ipc.Start();
            _webServer = new Web.MiniHttpServer(_engine, settings);
            _webServer.Start();

            // Règle pare-feu du port web : sans elle, le port resterait fermé après une
            // désinstallation/réinstallation (le nettoyage du désinstalleur l'a retirée)
            // jusqu'à ce qu'on clique « Appliquer » sur le serveur Web.
            if (settings.WebEnabled)
                FirewallHelper.UpdateFirewallRule(settings.WebPort);
            else
                FirewallHelper.RemoveRule();

            // Purge périodique des OTP expirés (évite la fuite mémoire sur _pendingOtps)
            // Fréquence : toutes les 5 min = même durée que OtpExpiryMinutes
            _otpPurgeTimer = new Timer(
                _ => LoginService.PurgeExpired(),
                null,
                TimeSpan.FromMinutes(5),
                TimeSpan.FromMinutes(5));

            CoreLog.Write("Purge OTP : timer démarré (toutes les 5 min)");
            CoreLog.Write("Service en attente (Thread.Sleep Infinite).");
            Thread.Sleep(Timeout.Infinite);
        }
        
        internal static void RestartWebServer()
        {
            try
            {
                _webServer?.Stop();
                Thread.Sleep(500);

                var settings = NetMonitorSettings.Load();

                if (settings.WebEnabled)
                    FirewallHelper.UpdateFirewallRule(settings.WebPort);
                else
                    FirewallHelper.RemoveRule();                            // ? AJOUT

                _webServer = new Web.MiniHttpServer(_engine, settings);
                _webServer.Start();

                CoreLog.Write($"WebServer redémarré (enabled={settings.WebEnabled}, port={settings.WebPort})");
            }
            catch (Exception ex)
            {
                CoreLog.Write("Erreur RestartWebServer : " + ex.Message);
            }
        }
    }
}