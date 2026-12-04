using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;

namespace SystemMonitor.Tray
{
    /// <summary>
    /// Préférences du Tray : fenêtre des niveaux affichée ou non, toujours au premier
    /// plan, et sa position.
    ///
    /// Fichier par utilisateur, dans %LOCALAPPDATA%\MCEMonitor : le Tray tourne sous le
    /// compte de la session, qui n'a pas forcément le droit d'écrire dans ProgramData.
    /// Un fichier illisible ne bloque rien : on repart des valeurs par défaut.
    /// </summary>
    public sealed class PreferencesTray
    {
        private static readonly string Dossier = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MCEMonitor");

        private static readonly string Fichier = Path.Combine(Dossier, "SystemMonitorTray.config");

        public bool AfficherNiveaux   { get; set; }
        public bool ToujoursVisible   { get; set; } = true;

        /// <summary>Coin inférieur droit mémorisé. Vide : position par défaut.</summary>
        public int? PositionX { get; set; }
        public int? PositionY { get; set; }

        public static PreferencesTray Charger()
        {
            var p = new PreferencesTray();

            try
            {
                if (!File.Exists(Fichier)) return p;

                foreach (string ligne in File.ReadAllLines(Fichier))
                {
                    int egal = ligne.IndexOf('=');
                    if (egal <= 0) continue;

                    string cle = ligne.Substring(0, egal).Trim();
                    string valeur = ligne.Substring(egal + 1).Trim();

                    switch (cle)
                    {
                        case "AfficherNiveaux":
                            p.AfficherNiveaux = bool.TryParse(valeur, out bool a) && a;
                            break;

                        case "ToujoursVisible":
                            p.ToujoursVisible = bool.TryParse(valeur, out bool t) && t;
                            break;

                        case "PositionX":
                            if (int.TryParse(valeur, out int x)) p.PositionX = x;
                            break;

                        case "PositionY":
                            if (int.TryParse(valeur, out int y)) p.PositionY = y;
                            break;
                    }
                }
            }
            catch
            {
                // Préférences illisibles : on garde les valeurs par défaut.
            }

            return p;
        }

        public void Enregistrer()
        {
            try
            {
                Directory.CreateDirectory(Dossier);

                var lignes = new List<string>
                {
                    "# Preferences du Tray SystemMonitor",
                    $"AfficherNiveaux={AfficherNiveaux.ToString().ToLowerInvariant()}",
                    $"ToujoursVisible={ToujoursVisible.ToString().ToLowerInvariant()}"
                };

                if (PositionX.HasValue) lignes.Add($"PositionX={PositionX.Value}");
                if (PositionY.HasValue) lignes.Add($"PositionY={PositionY.Value}");

                File.WriteAllLines(Fichier, lignes, Encoding.UTF8);
            }
            catch
            {
                // Ne jamais empecher le Tray de fonctionner pour des preferences.
            }
        }
    }
}
