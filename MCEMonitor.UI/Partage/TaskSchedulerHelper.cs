using System;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;

namespace MCEMonitor.Utils
{
    public static class TaskSchedulerHelper
    {
        private const int QUERY_TIMEOUT_MS = 5000;   // schtasks /Query
        private const int ADMIN_TIMEOUT_MS = 30000;  // schtasks /Create|Delete|Run avec UAC

        // ============================================================
        // WAKE MONITOR
        // ============================================================
        public static string CreateWakeTask()
        {
            string exe = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "MCEMonitor",
                "WakeMonitor.exe"
            );

            // Réveil depuis l'hibernation (Power-Troubleshooter 1) ou depuis une veille
            // normale S3 (Kernel-Power 130/131 — Windows n'écrit pas d'événement
            // Power-Troubleshooter pour ce cas).
            string query =
                "\"*[System[(Provider[@Name='Microsoft-Windows-Power-Troubleshooter'] and EventID=1) " +
                "or (Provider[@Name='Microsoft-Windows-Kernel-Power'] and (EventID=130 or EventID=131))]]\"";

            return RunAdmin(
                "schtasks /Create /TN \"MCEMonitor_WakeMonitor\" " +
                "/SC ONEVENT /EC System /MO " + query + " " +
                $"/TR \"\\\"{exe}\\\"\" /RU SYSTEM /RL HIGHEST /F"
            );
        }

        public static string DeleteWakeTask()
            => RunAdmin("schtasks /Delete /TN \"MCEMonitor_WakeMonitor\" /F");

        // ------------------------------------------------------------
        //  Réveil programmé : envoie un paquet magique aux MAC de la liste
        //  à l'heure choisie. La tâche relance le même exécutable avec
        //  l'argument « --send-wol », qui court-circuite la détection de
        //  réveil et se contente d'émettre.
        // ------------------------------------------------------------
        public static string CreateWolScheduleTask(string heure)
        {
            string exe = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "MCEMonitor",
                "WakeMonitor.exe"
            );

            return RunAdmin(
                "schtasks /Create /TN \"MCEMonitor_WolSchedule\" " +
                $"/SC DAILY /ST {heure} " +
                $"/TR \"\\\"{exe}\\\" --send-wol\" /RU SYSTEM /RL HIGHEST /F"
            );
        }

        public static string DeleteWolScheduleTask()
            => RunAdmin("schtasks /Delete /TN \"MCEMonitor_WolSchedule\" /F");

        public static bool WolScheduleTaskExists()
            => QueryTask("MCEMonitor_WolSchedule");

        public static bool WakeTaskExists()
            => QueryTask("MCEMonitor_WakeMonitor");

        // ============================================================
        // MEDIA MONITOR – SERVICE (DÉMARRAGE AUTOMATIQUE)
        // ============================================================
        public static string CreateMediaMonitorServiceTask()
        {
            string exePath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "MCEMonitor",
                "MediaMonitor.Service.exe"
            );

            if (!File.Exists(exePath))
                return "ERREUR : MediaMonitor.Service.exe introuvable.";

            return RunAdmin(
                "schtasks /Create /TN \"MCEMonitor_MediaMonitorService\" " +
                "/SC ONSTART " +
                $"/TR \"\\\"{exePath}\\\"\" /RU SYSTEM /RL HIGHEST /F"
            );
        }

        public static string DeleteMediaMonitorServiceTask()
            => RunAdmin("schtasks /Delete /TN \"MCEMonitor_MediaMonitorService\" /F");

        public static bool MediaMonitorServiceTaskExists()
            => QueryTask("MCEMonitor_MediaMonitorService");

        // ============================================================
        // SHUTDOWN (ON / OFF)
        // ============================================================
        public static string CreateShutdownTask(int hour, int minute, string mode)
        {
            // Environment.ProcessPath remplace Application.ExecutablePath (WinForms) :
            // même valeur en .NET 8, et le fichier reste compilable sans WinForms,
            // ce qui permet de le partager avec l'interface WPF.
            string exePath = Environment.ProcessPath ?? string.Empty;

            int taskHour   = hour;
            int taskMinute = minute - 5;   // 5 min avant l'heure réelle

            if (taskMinute < 0)
            {
                taskMinute += 60;
                taskHour   -= 1;
                if (taskHour < 0) taskHour += 24;
            }

            return RunAdmin(
                "schtasks /Create /TN \"MCEMonitor_Shutdown\" " +
                "/SC DAILY /ST " + $"{taskHour:D2}:{taskMinute:D2} " +
                $"/TR \"\\\"{exePath}\\\" --run-scheduled {mode}\" " +
                "/RU SYSTEM /RL HIGHEST /F"
            );
        }

        public static string DeleteShutdownTask()
            => RunAdmin("schtasks /Delete /TN \"MCEMonitor_Shutdown\" /F");

        public static bool ShutdownTaskExists()
            => QueryTask("MCEMonitor_Shutdown");

        public static (int hour, int minute)? GetShutdownTaskTime()
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName               = "schtasks.exe",
                    Arguments              = "/Query /TN \"MCEMonitor_Shutdown\" /V /FO LIST",
                    RedirectStandardOutput = true,
                    RedirectStandardError  = true,
                    UseShellExecute        = false,
                    CreateNoWindow         = true,
                    StandardOutputEncoding = Encoding.GetEncoding(850),
                    StandardErrorEncoding  = Encoding.GetEncoding(850)
                };

                using var p = Process.Start(psi);
                if (p == null) return null;

                Task<string> outTask = p.StandardOutput.ReadToEndAsync();
                Task<string> errTask = p.StandardError.ReadToEndAsync();

                if (!p.WaitForExit(QUERY_TIMEOUT_MS))
                {
                    try { p.Kill(true); } catch { }
                    return null;
                }

                string output = SafeResult(outTask);

                foreach (var line in output.Split('\n'))
                {
                    // Attention : selon la locale, "Heure de début" peut être mal encodé
                    // (dtbut dans le fichier source d'origine). On reste tolérant.
                    string trimmed = line.Trim();
                    if (trimmed.StartsWith("Heure de d", StringComparison.OrdinalIgnoreCase))
                    {
                        string[] parts = trimmed.Split(':');
                        if (parts.Length >= 2)
                        {
                            string time = parts[^1].Trim();
                            string[] hhmm = time.Split(':');
                            if (hhmm.Length >= 2 &&
                                int.TryParse(hhmm[0], out int h) &&
                                int.TryParse(hhmm[1], out int m))
                            {
                                return (h, m);
                            }
                        }
                    }
                }

                return null;
            }
            catch
            {
                return null;
            }
        }

        public static string? GetShutdownTaskMode()
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName               = "schtasks.exe",
                    Arguments              = "/Query /TN \"MCEMonitor_Shutdown\" /V /FO LIST",
                    RedirectStandardOutput = true,
                    RedirectStandardError  = true,
                    UseShellExecute        = false,
                    CreateNoWindow         = true,
                    StandardOutputEncoding = Encoding.GetEncoding(850),
                    StandardErrorEncoding  = Encoding.GetEncoding(850)
                };

                using var p = Process.Start(psi);
                if (p == null) return null;

                Task<string> outTask = p.StandardOutput.ReadToEndAsync();
                Task<string> errTask = p.StandardError.ReadToEndAsync();

                if (!p.WaitForExit(QUERY_TIMEOUT_MS))
                {
                    try { p.Kill(true); } catch { }
                    return null;
                }

                string output = SafeResult(outTask).ToLowerInvariant();

                if (output.Contains("--run-scheduled sleep"))    return "sleep";
                if (output.Contains("--run-scheduled shutdown")) return "shutdown";

                return null;
            }
            catch
            {
                return null;
            }
        }

        // ============================================================
        // ROM MONITOR
        // ============================================================
        public static string CreateRomMonitorTask()
        {
            string exePath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "MCEMonitor",
                "RomMonitor.Service.exe"
            );

            if (!File.Exists(exePath))
                return "ERREUR : RomMonitor.Service.exe introuvable.";

            return RunAdmin(
                "schtasks /Create /TN \"MCEMonitor_RomMonitorService\" " +
                "/SC ONSTART " +
                $"/TR \"\\\"{exePath}\\\"\" /RU SYSTEM /RL HIGHEST /F"
            );
        }

        public static string DeleteRomMonitorTask()
            => RunAdmin("schtasks /Delete /TN \"MCEMonitor_RomMonitorService\" /F");

        public static bool RomMonitorTaskExists()
            => QueryTask("MCEMonitor_RomMonitorService");

        // ============================================================
        // SYSTEM MONITOR
        // ============================================================
        public static string CreateSystemMonitorTask()
        {
            string exePath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "MCEMonitor",
                "SystemMonitor.Service.exe"
            );

            if (!File.Exists(exePath))
                return "ERREUR : SystemMonitor.Service.exe introuvable.";

            return RunAdmin(
                "schtasks /Create /TN \"MCEMonitor_SystemMonitorService\" " +
                "/SC ONSTART " +
                $"/TR \"\\\"{exePath}\\\"\" /RU SYSTEM /RL HIGHEST /F"
            );
        }

        public static string DeleteSystemMonitorTask()
            => RunAdmin("schtasks /Delete /TN \"MCEMonitor_SystemMonitorService\" /F");

        public static bool SystemMonitorTaskExists()
            => QueryTask("MCEMonitor_SystemMonitorService");

        // ============================================================
        // NET MONITOR
        // ============================================================
        public static string CreateNetMonitorTask()
        {
            string exePath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "MCEMonitor",
                "NetMonitor.Service.exe"
            );

            if (!File.Exists(exePath))
                return "ERREUR : NetMonitor.Service.exe introuvable.";

            return RunAdmin(
                "schtasks /Create /TN \"MCEMonitor_NetMonitorService\" " +
                "/SC ONSTART " +
                $"/TR \"\\\"{exePath}\\\"\" /RU SYSTEM /RL HIGHEST /F"
            );
        }

        public static string DeleteNetMonitorTask()
            => RunAdmin("schtasks /Delete /TN \"MCEMonitor_NetMonitorService\" /F");

        public static bool NetMonitorTaskExists()
            => QueryTask("MCEMonitor_NetMonitorService");

        // ============================================================
        // STOP MONITOR
        // ============================================================
        public static string CreateStopTask()
        {
            string exe = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "MCEMonitor",
                "StopMonitor.exe"
            );

            StringBuilder sb = new StringBuilder();

            sb.AppendLine(RunAdmin(
                "schtasks /Create /TN \"MCEMonitor_StopMonitor_Shutdown\" " +
                "/SC ONEVENT /EC System " +
                "/MO \"*[System[(EventID=1074 or EventID=6006 or EventID=6008)]]\" " +
                $"/TR \"\\\"{exe}\\\" shutdown\" /RU SYSTEM /RL HIGHEST /F"
            ));

            sb.AppendLine(RunAdmin(
                "schtasks /Create /TN \"MCEMonitor_StopMonitor_Boot\" " +
                "/SC ONSTART " +
                $"/TR \"\\\"{exe}\\\" boot\" /RU SYSTEM /RL HIGHEST /F"
            ));

            return sb.ToString();
        }

        public static string DeleteStopTask()
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine(RunAdmin("schtasks /Delete /TN \"MCEMonitor_StopMonitor_Shutdown\" /F"));
            sb.AppendLine(RunAdmin("schtasks /Delete /TN \"MCEMonitor_StopMonitor_Boot\" /F"));
            return sb.ToString();
        }

        public static bool StopTaskExists()
            => QueryTask("MCEMonitor_StopMonitor_Shutdown") ||
               QueryTask("MCEMonitor_StopMonitor_Boot");

        // ============================================================
        // RENOUVELLEMENT DU CERTIFICAT HTTPS
        // ============================================================

        private const string NomTacheCertRenew = "MCEMonitor_CertRenew";

        /// <summary>
        /// Tâche quotidienne qui relance lego : il ne renouvelle que s'il reste moins
        /// de trente jours, donc une exécution quotidienne ne coûte rien.
        ///
        /// Elle tourne en SYSTEM, comme les autres : le jeton, chiffré en DPAPI
        /// machine, reste déchiffrable par ce compte.
        /// </summary>
        public static string CreateCertRenewTask()
        {
            // 18:00 plutôt que 04:00 : le serveur dort la nuit, et une tâche manquée
            // n'est rattrapée qu'au démarrage suivant.
            string demain = DateTime.Today.AddDays(1).ToString("yyyy-MM-dd");

            string declencheur = $@"    <CalendarTrigger>
      <StartBoundary>{demain}T18:00:00</StartBoundary>
      <Enabled>true</Enabled>
      <ScheduleByDay>
        <DaysInterval>1</DaysInterval>
      </ScheduleByDay>
    </CalendarTrigger>";

            return CreerTacheParallel(NomTacheCertRenew,
                "Renouvellement du certificat Let's Encrypt (lego ne fait rien au-delà de trente jours)",
                declencheur, "--renew-cert");
        }

        public static string DeleteCertRenewTask()
            => RunAdmin($"schtasks /Delete /TN \"{NomTacheCertRenew}\" /F");

        public static bool CertRenewTaskExists()
            => QueryTask(NomTacheCertRenew);

        private const string NomTacheCaddy = "MCEMonitor_Caddy";

        /// <summary>
        /// Démarre la passerelle au boot, comme les services des modules. Caddy se
        /// détache ensuite : la tâche n'a rien à surveiller.
        /// </summary>
        public static string CreateCaddyTask()
        {
            // Trente secondes de délai : au démarrage, les modules doivent déjà être
            // en train de se lancer. Et la politique parallèle évite le refus d une
            // instance au profit d une autre tâche du même exécutable.
            string declencheur = @"    <BootTrigger>
      <Enabled>true</Enabled>
      <Delay>PT30S</Delay>
    </BootTrigger>";

            return CreerTacheParallel(NomTacheCaddy,
                "Passerelle Caddy : publie les modules en HTTPS au démarrage de la machine",
                declencheur, "--run-gateway");
        }

        public static string DeleteCaddyTask()
            => RunAdmin($"schtasks /Delete /TN \"{NomTacheCaddy}\" /F");

        public static bool CaddyTaskExists()
            => QueryTask(NomTacheCaddy);

        private const string NomTacheDdns = "MCEMonitor_Ddns";

        /// <summary>
        /// Mise à jour de l'enregistrement A toutes les quinze minutes. Plus fréquent
        /// que le renouvellement : un changement d'IP publique coupe l'accès, et il
        /// faut le rattraper vite.
        /// </summary>
        public static string CreateDdnsTask()
        {
            string aujourdhui = DateTime.Today.ToString("yyyy-MM-dd");

            string declencheur = $@"    <CalendarTrigger>
      <StartBoundary>{aujourdhui}T00:00:00</StartBoundary>
      <Enabled>true</Enabled>
      <Repetition>
        <Interval>PT15M</Interval>
        <Duration>P1D</Duration>
        <StopAtDurationEnd>false</StopAtDurationEnd>
      </Repetition>
      <ScheduleByDay>
        <DaysInterval>1</DaysInterval>
      </ScheduleByDay>
    </CalendarTrigger>";

            return CreerTacheParallel(NomTacheDdns,
                "Mise à jour des enregistrements A toutes les quinze minutes",
                declencheur, "--update-ddns");
        }

        public static string DeleteDdnsTask()
            => RunAdmin($"schtasks /Delete /TN \"{NomTacheDdns}\" /F");

        public static bool DdnsTaskExists()
            => QueryTask(NomTacheDdns);

        // ============================================================
        // OUTILS COMMUNS
        // ============================================================
        /// <summary>
        /// Crée une tâche depuis un XML, seule façon de fixer
        /// MultipleInstancesPolicy : « schtasks /Create » n'expose pas cette option.
        ///
        /// La politique est Parallel. Sans elle, Windows refuse de lancer une tâche si
        /// une AUTRE instance de MCEMonitor.exe tourne déjà — les trois tâches de
        /// l'accès distant se gênent alors au démarrage, et l'une d'elles est
        /// silencieusement abandonnée (ERROR_REQUEST_REFUSED).
        /// </summary>
        private static string CreerTacheParallel(string nom, string description,
                                                 string declencheurs, string arguments)
        {
            string exePath = Environment.ProcessPath ?? string.Empty;

            if (!File.Exists(exePath))
                return "ERREUR : MCEMonitor.exe introuvable.";

            string commande = System.Security.SecurityElement.Escape(exePath) ?? exePath;
            string args = System.Security.SecurityElement.Escape(arguments) ?? arguments;
            string desc = System.Security.SecurityElement.Escape(description) ?? description;

            string xml = $@"<?xml version=""1.0"" encoding=""UTF-16""?>
<Task version=""1.4"" xmlns=""http://schemas.microsoft.com/windows/2004/02/mit/task"">
  <RegistrationInfo>
    <Description>{desc}</Description>
  </RegistrationInfo>
  <Triggers>
{declencheurs}
  </Triggers>
  <Principals>
    <Principal id=""Author"">
      <UserId>S-1-5-18</UserId>
      <RunLevel>HighestAvailable</RunLevel>
    </Principal>
  </Principals>
  <Settings>
    <MultipleInstancesPolicy>Parallel</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <StartWhenAvailable>true</StartWhenAvailable>
    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
    <AllowStartOnDemand>true</AllowStartOnDemand>
    <RunOnlyIfIdle>false</RunOnlyIfIdle>
    <WakeToRun>false</WakeToRun>
    <ExecutionTimeLimit>PT2H</ExecutionTimeLimit>
    <Enabled>true</Enabled>
    <Hidden>false</Hidden>
  </Settings>
  <Actions Context=""Author"">
    <Exec>
      <Command>{commande}</Command>
      <Arguments>{args}</Arguments>
    </Exec>
  </Actions>
</Task>";

            string fichier = Path.Combine(Path.GetTempPath(), nom + ".xml");

            try
            {
                // schtasks attend un fichier Unicode, pas de l UTF-8.
                File.WriteAllText(fichier, xml, Encoding.Unicode);

                return RunAdmin($"schtasks /Create /TN \"{nom}\" /XML \"{fichier}\" /F");
            }
            catch (Exception ex)
            {
                return "ERREUR : " + ex.Message;
            }
            finally
            {
                try { if (File.Exists(fichier)) File.Delete(fichier); } catch { }
            }
        }

        private static bool QueryTask(string taskName)
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName               = "schtasks.exe",
                    Arguments              = $"/Query /TN \"{taskName}\"",
                    RedirectStandardOutput = true,
                    RedirectStandardError  = true,
                    UseShellExecute        = false,
                    CreateNoWindow         = true,
                    StandardOutputEncoding = Encoding.GetEncoding(850),
                    StandardErrorEncoding  = Encoding.GetEncoding(850)
                };

                using var p = Process.Start(psi);
                if (p == null) return false;

                Task<string> outTask = p.StandardOutput.ReadToEndAsync();
                Task<string> errTask = p.StandardError.ReadToEndAsync();

                if (!p.WaitForExit(QUERY_TIMEOUT_MS))
                {
                    try { p.Kill(true); } catch { }
                    return false;
                }

                string output = SafeResult(outTask);
                return output.Contains(taskName, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Exécute une commande schtasks avec élévation UAC et timeout dur.
        /// - Si le processus est déjà élevé ? capture stdout/stderr normalement.
        /// - Sinon ? UAC (UseShellExecute=true, pas de capture), timeout 30 s.
        /// </summary>
        private static string RunAdmin(string args)
        {
            const string exe = "schtasks.exe";

            // Extraire les arguments après "schtasks" si présents
            string realArgs = args.StartsWith("schtasks ", StringComparison.OrdinalIgnoreCase)
                ? args.Substring("schtasks ".Length)
                : args;

            bool isElevated = IsProcessElevated();
            bool needUac    = !isElevated;

            var psi = new ProcessStartInfo
            {
                FileName               = exe,
                Arguments              = realArgs,
                UseShellExecute        = needUac,          // obligatoire avec runas
                RedirectStandardOutput = !needUac,
                RedirectStandardError  = !needUac,
                CreateNoWindow         = !needUac,
                StandardOutputEncoding = needUac ? null : Encoding.GetEncoding(850),
                StandardErrorEncoding  = needUac ? null : Encoding.GetEncoding(850)
            };

            if (needUac)
                psi.Verb = "runas";

            try
            {
                using var p = Process.Start(psi);
                if (p == null) return "ERREUR : démarrage schtasks impossible.";

                if (needUac)
                {
                    // Mode UAC : pas de capture possible
                    if (!p.WaitForExit(ADMIN_TIMEOUT_MS))
                    {
                        try { p.Kill(true); } catch { }
                        return "ERREUR : timeout UAC/schtasks (30s).";
                    }

                    return p.ExitCode == 0
                        ? "OK"
                        : $"ERREUR : schtasks code {p.ExitCode}.";
                }

                // Mode capturé
                Task<string> outTask = p.StandardOutput.ReadToEndAsync();
                Task<string> errTask = p.StandardError.ReadToEndAsync();

                if (!p.WaitForExit(ADMIN_TIMEOUT_MS))
                {
                    try { p.Kill(true); } catch { }
                    return "ERREUR : timeout schtasks (30s).";
                }

                string output = SafeResult(outTask);
                string error  = SafeResult(errTask);

                return string.IsNullOrWhiteSpace(error) ? output : error;
            }
            catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                return "ERREUR : UAC refusé par l'utilisateur.";
            }
            catch (Exception ex)
            {
                return "ERREUR : " + ex.Message;
            }
        }

        private static bool IsProcessElevated()
        {
            try
            {
                using var identity = WindowsIdentity.GetCurrent();
                var principal = new WindowsPrincipal(identity);
                return principal.IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch
            {
                return false;
            }
        }

        private static string SafeResult(Task<string> t)
        {
            try { return t.Wait(1000) ? (t.Result ?? "") : ""; }
            catch { return ""; }
        }

        // ============================================================
        //  TRAY DES MODULES : démarrage à l'ouverture de session
        //
        //  Un Tray ne peut pas être lancé par son service : celui-ci tourne en
        //  session 0 (SYSTEM), où il n'y a aucun bureau. Une tâche ONLOGON le
        //  démarre dans la session de l'utilisateur ; le Tray attend ensuite son
        //  service et se ferme s'il n'arrive pas. Mécanisme de l'ancienne
        //  interface WinForms, rétabli à l'identique.
        // ============================================================

        public const string TacheTrayMedia  = "MCEMonitor_MediaMonitorTray";
        public const string TacheTrayRom    = "MCEMonitor_RomMonitorTray";
        public const string TacheTraySystem = "MCEMonitor_SystemMonitorTray";
        public const string TacheTrayNet    = "MCEMonitor_NetMonitorTray";

        public static bool MediaTrayTaskExists()  => QueryTask(TacheTrayMedia);
        public static bool RomTrayTaskExists()    => QueryTask(TacheTrayRom);
        public static bool SystemTrayTaskExists() => QueryTask(TacheTraySystem);
        public static bool NetTrayTaskExists()    => QueryTask(TacheTrayNet);

        public static string CreateMediaTrayTask()  => CreerTacheTray(TacheTrayMedia,  "MediaMonitor.Tray.exe");
        public static string CreateRomTrayTask()    => CreerTacheTray(TacheTrayRom,    "RomMonitor.Tray.exe");
        public static string CreateSystemTrayTask() => CreerTacheTray(TacheTraySystem, "SystemMonitor.Tray.exe");
        public static string CreateNetTrayTask()    => CreerTacheTray(TacheTrayNet,    "NetMonitor.Tray.exe");

        public static string DeleteMediaTrayTask()  => SupprimerTache(TacheTrayMedia);
        public static string DeleteRomTrayTask()    => SupprimerTache(TacheTrayRom);
        public static string DeleteSystemTrayTask() => SupprimerTache(TacheTraySystem);
        public static string DeleteNetTrayTask()    => SupprimerTache(TacheTrayNet);

        private static string CreerTacheTray(string nomTache, string nomExe)
        {
            string exePath = TrouverTray(nomExe);

            if (exePath.Length == 0)
                return "ERREUR : " + nomExe + " introuvable.";

            return RunAdmin(
                $"schtasks /Create /TN \"{nomTache}\" " +
                "/SC ONLOGON " +
                $"/TR \"\\\"{exePath}\\\"\" /RL HIGHEST /F"
            );
        }

        private static string SupprimerTache(string nomTache)
            => RunAdmin($"schtasks /Delete /TN \"{nomTache}\" /F");

        private static string TrouverTray(string nomExe)
        {
            foreach (var racine in new[]
                     {
                         Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                         Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
                     })
            {
                string chemin = Path.Combine(racine, "MCEMonitor", nomExe);

                if (File.Exists(chemin))
                    return chemin;
            }

            return "";
        }
    }
}