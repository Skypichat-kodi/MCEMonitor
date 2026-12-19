using System;
using System.IO;
using System.Collections.Generic;

namespace WakeMonitor
{
    public class WakeMonitorSettings
    {
        // Options de l'onglet WakeMonitor (WakeMonitor.config)
        public bool IncludePublicIP { get; set; } = true;
        public bool IncludeLocalIP { get; set; } = true;
        public bool IncludeMAC { get; set; } = true;
        public bool IncludeUSB { get; set; } = true;
        public bool IncludeCause { get; set; } = true;
        public bool IncludeDuration { get; set; } = true;

        // Liste blanche WOL
        public List<string> AllowedWolMacs { get; set; } = new();

        public static WakeMonitorSettings Load()
        {
            string programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            string dir = Path.Combine(programData, "MCEMonitor");
            Directory.CreateDirectory(dir);

            var settings = new WakeMonitorSettings();

            // Les cases de l'onglet WakeMonitor — Inclure IP publique, locale, MAC, USB,
            // cause, durée. Sans fichier, tout est inclus (valeurs par défaut).
            string configFile = Path.Combine(dir, "WakeMonitor.config");

            if (File.Exists(configFile))
            {
                foreach (var ligne in File.ReadAllLines(configFile))
                {
                    if (string.IsNullOrWhiteSpace(ligne) || ligne.TrimStart().StartsWith("#")) continue;

                    var parties = ligne.Split('=', 2);
                    if (parties.Length != 2) continue;

                    string cle = parties[0].Trim();
                    bool valeur = parties[1].Trim().Equals("true", StringComparison.OrdinalIgnoreCase);

                    switch (cle)
                    {
                        case "IncludePublicIP": settings.IncludePublicIP = valeur; break;
                        case "IncludeLocalIP":  settings.IncludeLocalIP  = valeur; break;
                        case "IncludeMAC":      settings.IncludeMAC      = valeur; break;
                        case "IncludeUSB":      settings.IncludeUSB      = valeur; break;
                        case "IncludeCause":    settings.IncludeCause    = valeur; break;
                        case "IncludeDuration": settings.IncludeDuration = valeur; break;
                    }
                }
            }

            // Lecture whitelist
            string macFile = Path.Combine(dir, "AllowedWolMacs.txt");

            if (File.Exists(macFile))
            {
                foreach (var mac in File.ReadAllLines(macFile))
                {
                    string clean = mac.Trim().ToUpper();
                    if (clean.Length > 0)
                        settings.AllowedWolMacs.Add(clean);
                }
            }

            return settings;
        }
    }
}

