using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace MediaMonitor.Service.Service
{
    /// <summary>
    /// Charge les configurations (Shutdown.config, MediaMonitor.config).
    /// </summary>
    public static class ConfigLoader
    {
        private static readonly string ConfigFolder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "MCEMonitor"
        );

        /// <summary>
        /// Lit Shutdown.config et renvoie (hour, minute), ou null si absent.
        /// </summary>
        public static (int hour, int minute)? LoadShutdownTime()
        {
            try
            {
                string path = Path.Combine(ConfigFolder, "Shutdown.config");
                if (!File.Exists(path))
                    return null;

                var lines = File.ReadAllLines(path);

                int hour = -1;
                int minute = -1;

                foreach (var line in lines)
                {
                    if (line.StartsWith("Hour="))
                        hour = int.Parse(line.Split('=')[1]);

                    if (line.StartsWith("Minute="))
                        minute = int.Parse(line.Split('=')[1]);
                }

                return (hour >= 0 && minute >= 0) ? (hour, minute) : null;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Charge l'état d'activation de l'envoi d'email.
        /// </summary>
        public static bool LoadEmailEnabled() => LoadBool("EmailEnabled") ?? true;

        /// <summary>
        /// Charge l'état d'activation du journal du service. Coupé par défaut ;
        /// ce réglage était jusqu'ici perdu à chaque redémarrage du service
        /// (simple champ statique), et la case de l'interface ne restait pas cochée.
        /// </summary>
        public static bool LoadLogEnabled() => LoadBool("LogEnabled") ?? false;

        private static string ConfigPath => Path.Combine(ConfigFolder, "MediaMonitor.config");

        /// <summary>Lit une clé booléenne de MediaMonitor.config, ou null si absente.</summary>
        private static bool? LoadBool(string cle)
        {
            try
            {
                if (!File.Exists(ConfigPath))
                    return null;

                foreach (var ligne in File.ReadAllLines(ConfigPath))
                {
                    if (ligne.StartsWith(cle + "=", StringComparison.OrdinalIgnoreCase))
                        return ligne.Split('=', 2)[1].Trim().Equals("true", StringComparison.OrdinalIgnoreCase);
                }

                return null;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>Écrit une clé booléenne dans MediaMonitor.config en gardant les autres lignes.</summary>
        public static void SaveBool(string cle, bool valeur)
        {
            try
            {
                Directory.CreateDirectory(ConfigFolder);

                var lignes = File.Exists(ConfigPath)
                    ? File.ReadAllLines(ConfigPath).ToList()
                    : new List<string>();

                string nouvelle = cle + "=" + (valeur ? "true" : "false");
                int i = lignes.FindIndex(l => l.StartsWith(cle + "=", StringComparison.OrdinalIgnoreCase));

                if (i >= 0) lignes[i] = nouvelle;
                else lignes.Add(nouvelle);

                File.WriteAllLines(ConfigPath, lignes);
            }
            catch { }
        }
    }
}