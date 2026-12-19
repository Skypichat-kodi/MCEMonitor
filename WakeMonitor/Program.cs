using System;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using System.Linq;

namespace WakeMonitor
{
    internal class Program
    {
        private static Mutex? _mutex;

        static async Task Main(string[] args)
        {
            // Mode émission : lancé par la tâche planifiée du réveil programmé.
            // Il ne constate rien, il réveille — donc ni mutex, ni lecture des
            // événements de veille.
            if (args.Any(a => string.Equals(a, "--send-wol", StringComparison.OrdinalIgnoreCase)))
            {
                var planification = WolScheduleSettings.Load();

                if (!planification.Enabled)
                {
                    LogHelper.Write("Réveil programmé désactivé : aucun paquet envoyé.");
                    return;
                }

                var envoyees = WolSender.EnvoyerAUxMacsAutorisees(out var erreurs);

                LogHelper.Write($"Réveil programmé ({planification.Time}) : " +
                                $"{envoyees.Count} paquet(s) envoyé(s)" +
                                (envoyees.Count > 0 ? " — " + string.Join(", ", envoyees) : ""));

                foreach (string erreur in erreurs)
                    LogHelper.Write("  échec : " + erreur);

                return;
            }

            bool createdNew;
            _mutex = new Mutex(true, "Global\\MCEMonitor_WakeMonitor", out createdNew);
            if (!createdNew)
                return;

            LogHelper.Clear();
            LogHelper.Write("WakeMonitor démarré.");

            try
            {
                // 1) Vérification du vrai réveil Power-Troubleshooter
                if (!WakeEventFilter.IsRealWakeEvent())
                {
                    LogHelper.Write("Événement ignoré : aucun événement de réveil trouvé.");
                    return;
                }

                LogHelper.Write("Réveil détecté (Power-Troubleshooter ou Kernel-Power).");

                var cfg  = EmailConfig.Load();
                var opt  = WakeMonitorSettings.Load();
                var wake = WakeEventReader.GetLastWakeInfo();

                string ipLocal  = NetworkInfo.GetActiveIp();
                string macLocal = NetworkInfo.GetActiveMac();
                string publicIp = await PublicIP.GetPublicIP();
                string usb      = UsbDeviceDetector.GetLastUsbDevice();

                // --- Cause du réveil ---
                // Les champs structurés de l'événement passent avant le texte :
                // une minuterie donne son nom (WakeTimerOwner), un périphérique son
                // libellé (WakeSourceText).
                string cause = CauseLisible(wake);

                // Détection WOL depuis hibernation S4
                if (cause == "Inconnue" && IsWolFromHibernate())
                {
                    cause = "Wake-on-LAN (depuis hibernation S4)";
                }

                // 2) Analyse WOL via stratégie hybride
                var wol = WolDetectionStrategy.Detect(wake, macLocal, opt);

                // Bloc visuel si Windows a mal classé le réveil
                string wolCorrectionBlock = "";
                if (wake.IsLikelyWol)
                {
                    wolCorrectionBlock = @"
<div style='background:#e8f4ff;border-left:4px solid #3498db;padding:10px;margin-bottom:15px'>
    <b>Cause réelle probable :</b> Wake-on-LAN (Magic Packet)<br>
    <span style='color:#555'>Windows a mal classé la source du réveil.</span>
</div>";
                }

                // 3) Log interne
                string duration = wake.SleepDuration.ToString(@"hh\:mm\:ss");

                LogHelper.WriteBlock("Infos réveil",
                    $"Réveil : {wake.WakeTime}\n" +
                    $"Sommeil : {wake.SleepTime}\n" +
                    $"Durée : {duration}\n" +
                    $"Cause : {cause}\n" +
                    $"USB : {usb}\n" +
                    $"Veille : {wake.SleepState} (hibernation={wake.DepuisHibernation}, S3={wake.DepuisS3})\n" +
                    $"Source : type={wake.WakeSourceType} texte='{wake.WakeSourceText}' minuterie='{wake.WakeTimerOwner}'\n" +
                    $"Verdict : {wol.Tag}\n" +
                    $"Machine : {Environment.MachineName}\n" +
                    $"Utilisateur : {Environment.UserName}\n" +
                    $"OS : {Environment.OSVersion}\n" +
                    $"Uptime : {TimeSpan.FromMilliseconds(Environment.TickCount64)}\n" +
                    $"IP locale : {ipLocal}\n" +
                    $"MAC : {macLocal}\n" +
                    $"IP publique : {publicIp}\n"
                );

                // 4) Sujet du mail
                string subject = $"WakeMonitor - {wol.Tag} ({wake.WakeTime:HH:mm:ss})";

                // 5) Corps du mail — seuls les champs cochés dans l'onglet WakeMonitor
                // y figurent (le journal ci-dessus garde tout).
                string body =
                    wol.HtmlBlock +
                    wolCorrectionBlock +
                    "<b>=== Détails du réveil ===</b><br>" +
                    $"<b>Heure de réveil :</b> {wake.WakeTime}<br>" +
                    $"<b>Heure d'endormissement :</b> {wake.SleepTime}<br>" +
                    (opt.IncludeDuration ? $"<b>Durée :</b> {duration}<br>" : "") +
                    (opt.IncludeCause    ? $"<b>Cause du réveil :</b> {cause}<br>" : "") +
                    (opt.IncludeUSB      ? $"<b>USB :</b> {usb}<br>" : "") +
                    $"<b>Machine :</b> {Environment.MachineName}<br>" +
                    $"<b>Utilisateur :</b> {Environment.UserName}<br>" +
                    $"<b>OS :</b> {Environment.OSVersion}<br>" +
                    $"<b>Uptime :</b> {TimeSpan.FromMilliseconds(Environment.TickCount64)}<br>" +
                    (opt.IncludeLocalIP  ? $"<b>IP locale :</b> {ipLocal}<br>" : "") +
                    (opt.IncludeMAC      ? $"<b>MAC locale :</b> {macLocal}<br>" : "") +
                    (opt.IncludePublicIP ? $"<b>IP publique :</b> {publicIp}<br>" : "");

                await EmailSender.SendAsync(cfg, subject, body, isHtml: true);

                LogHelper.Write("Email envoyé avec succès.");
            }
            catch (Exception ex)
            {
                LogHelper.Write("ERREUR : " + ex.Message);
            }

            LogHelper.Write("WakeMonitor terminé.");
        }

        // ---------------------------------------------------------
        // Cause du réveil, lue dans les champs structurés de l'événement
        // ---------------------------------------------------------

        private static string CauseLisible(WakeInfo wake)
        {
            if (!string.IsNullOrWhiteSpace(wake.WakeTimerOwner))
                return "Minuterie de tâche : " + wake.WakeTimerOwner;

            if (!string.IsNullOrWhiteSpace(wake.WakeSourceText))
                return wake.WakeSourceText;

            switch (wake.WakeSourceType)
            {
                case 1: return "Bouton d'alimentation";
                case 3: return "Sortie de veille vers hibernation";
                case 5: return "Périphérique";
                case 6: return "Minuterie";
            }

            string c = (wake.WakeCause ?? "").Trim();
            if (c.Length == 0 || c.Equals("Inconnu", StringComparison.OrdinalIgnoreCase)
                              || c.Equals("Inconnue", StringComparison.OrdinalIgnoreCase)
                              || c.Equals("Unknown", StringComparison.OrdinalIgnoreCase))
                return "Inconnue";

            return c;
        }

        // ---------------------------------------------------------
        // Détection WOL depuis hibernation S4
        // ---------------------------------------------------------

        private static bool IsWolFromHibernate()
        {
            bool armed = WasNetworkWakeArmedBeforeSleep();
            bool bootNet = IsBootTriggeredByNetwork();
            return armed && bootNet;
        }

        private static bool WasNetworkWakeArmedBeforeSleep()
        {
            try
            {
                var log = new EventLog("System");
                foreach (EventLogEntry entry in log.Entries.Cast<EventLogEntry>().Reverse())
                {
                    if (entry.Source == "Microsoft-Windows-Kernel-Power" &&
                        entry.Message.Contains("Wake Armed"))
                    {
                        if (entry.Message.Contains("Network"))
                            return true;

                        return false;
                    }
                }
            }
            catch { }

            return false;
        }

        private static bool IsBootTriggeredByNetwork()
        {
            try
            {
                var log = new EventLog("System");
                foreach (EventLogEntry entry in log.Entries.Cast<EventLogEntry>().Reverse())
                {
                    if (entry.InstanceId == 27 || entry.InstanceId == 29 || entry.InstanceId == 30)
                    {
                        string msg = entry.Message.ToLower();

                        bool noLocalInput = !msg.Contains("power button") &&
                                            !msg.Contains("keyboard") &&
                                            !msg.Contains("mouse") &&
                                            !msg.Contains("hid");

                        bool networkDriverLoaded = msg.Contains("ndis") ||
                                                   msg.Contains("realtek") ||
                                                   msg.Contains("e1r") ||
                                                   msg.Contains("amdpcie") ||
                                                   msg.Contains("pci-e");

                        return noLocalInput && networkDriverLoaded;
                    }
                }
            }
            catch { }

            return false;
        }
    }
}

