using System;
using System.IO;

namespace SystemMonitor.Tray
{
    /// <summary>
    /// Journal minimal du Tray : une ligne par incident, dans
    /// %LOCALAPPDATA%\MCEMonitor\SystemMonitorTray.log. Ne lève jamais.
    /// </summary>
    internal static class Journal
    {
        private const long TailleMaximale = 256 * 1024;

        private static readonly object Verrou = new();

        public static void Noter(string origine, Exception ex)
        {
            try
            {
                string dossier = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "MCEMonitor");

                Directory.CreateDirectory(dossier);

                string chemin = Path.Combine(dossier, "SystemMonitorTray.log");

                var fichier = new FileInfo(chemin);
                if (fichier.Exists && fichier.Length > TailleMaximale)
                    fichier.Delete();

                lock (Verrou)
                {
                    File.AppendAllText(chemin,
                        $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {origine}  {ex.GetType().Name} : {ex.Message}" +
                        Environment.NewLine);
                }
            }
            catch
            {
                // Un journal ne doit jamais faire tomber ce qu'il surveille.
            }
        }
    }
}
