using System;
using System.Text.RegularExpressions;

namespace MediaMonitor.Core.Services.Engine
{
    /// <summary>
    /// Résultat du parsing d'un titre TV DVBViewer.
    /// </summary>
    public class TvTitleInfo
    {
        public string CleanTitle { get; set; } = "";
        public int Saison { get; set; }
        public int Episode { get; set; }
        public string SeriesName { get; set; } = "";
        public string EpisodeName { get; set; } = "";
    }

    /// <summary>
    /// Parse les titres TV DVBViewer (Saison/Episode, SeriesName, EpisodeName).
    /// </summary>
    public static class TvTitleParser
    {
        /// <summary>
        /// Parse un titre DVBViewer. Les guides récents en emploient deux formes,
        /// et les deux doivent être reconnues :
        ///   « Série - Saison 6 / Episode 1 (2/2) : Titre »
        ///   « Série (Titre) S7 (13/24) »
        ///
        /// Règles :
        ///  Une description ajoutee par DVBViewer apres un tiret est retiree d'abord.
        ///  1. Saison X / Episode Y ? Saison + Episode + SeriesName + EpisodeName
        ///  2. Série (Titre) S7 (13/24) ? idem, le total est ignoré
        ///  3. Série - Épisode ? SeriesName + EpisodeName, sur le dernier tiret
        ///  4. Série : Épisode, ou Série || Épisode ? SeriesName + EpisodeName
        ///  5. Film / Doc / Mag ? titre conservé tel quel
        /// </summary>
        public static TvTitleInfo Parse(string nom)
        {
            var info = new TvTitleInfo();

            if (string.IsNullOrWhiteSpace(nom))
                return info;

            string work = nom.Trim();

            // DVBViewer ajoute une description apres le titre, separee par un tiret :
            //   « Série || Épisode - Jeu, Série Saison 0, France, 0+ »
            // Ses elements sont separes par des virgules. Sans ce retrait, la regle du
            // tiret prenait la description pour un nom d episode, et la regle de la
            // double barre ne voyait plus rien.
            //
            // Le test sur la virgule evite de couper un vrai titre : un nom d episode
            // contient rarement une virgule, une description en contient toujours.
            int idxDescription = work.LastIndexOf(" - ");
            if (idxDescription > 0)
            {
                string queue = work.Substring(idxDescription + 3);
                if (queue.IndexOf(',') >= 0)
                    work = work.Substring(0, idxDescription).Trim();
            }

            // --- RÈGLE 1 : « Série - Saison X / Episode Y [ : Titre ] » ---
            var mClassic = Regex.Match(work, @"Saison\s+(\d+)\s*/\s*Episode\s+(\d+)", RegexOptions.IgnoreCase);
            if (mClassic.Success)
            {
                info.Saison = int.Parse(mClassic.Groups[1].Value);
                info.Episode = int.Parse(mClassic.Groups[2].Value);

                // Le nom de serie s'arrete au mot « Saison » ; le tiret qui le
                // precede est retire. Sans ce repli, un titre commencant par
                // « Saison 0 » gardait tout le texte comme nom de serie.
                int idxSeason = work.IndexOf("Saison", StringComparison.OrdinalIgnoreCase);
                info.SeriesName = idxSeason > 0
                    ? work.Substring(0, idxSeason).Trim().TrimEnd('-', ' ').TrimEnd()
                    : "";

                int idxColon = work.LastIndexOf(" : ");
                if (idxColon > 0)
                {
                    info.EpisodeName = work.Substring(idxColon + 3).Trim();

                    int idxDashEp = info.EpisodeName.IndexOf(" - ");
                    if (idxDashEp > 0)
                        info.EpisodeName = info.EpisodeName.Substring(0, idxDashEp).Trim();
                }

                info.CleanTitle = info.SeriesName;
                return info;
            }

            // --- RÈGLE 2 : « Série (Titre de l'épisode) S7 (13/24) » ---
            // Format des guides récents : la saison et le numéro d'épisode sont
            // rejetés en fin de titre. Le total (24) est ignoré.
            var mModerne = Regex.Match(work,
                @"^(?<serie>.+?)(?:\s*\((?<episode>[^()]+)\))?\s*S(?<saison>\d+)\s*\(\s*(?<numero>\d+)\s*/\s*\d+\s*\)\s*$",
                RegexOptions.IgnoreCase);

            if (mModerne.Success)
            {
                info.SeriesName  = mModerne.Groups["serie"].Value.Trim().TrimEnd('-', ' ').TrimEnd();
                info.EpisodeName = mModerne.Groups["episode"].Success
                    ? mModerne.Groups["episode"].Value.Trim()
                    : "";
                info.Saison  = int.Parse(mModerne.Groups["saison"].Value);
                info.Episode = int.Parse(mModerne.Groups["numero"].Value);
                info.CleanTitle = info.SeriesName;
                return info;
            }

            // --- RÈGLE 3 : « Série - Épisode », sans saison ni numéro ---
            // Découpe sur le DERNIER «  -  » : « NCIS : Los Angeles - Guerre
            // personnelle » garde ainsi son nom entier, deux-points compris.
            int idxDash = work.LastIndexOf(" - ");
            if (idxDash > 0)
            {
                info.SeriesName  = work.Substring(0, idxDash).Trim();
                info.EpisodeName = work.Substring(idxDash + 3).Trim();
                info.CleanTitle  = info.SeriesName;
                return info;
            }

            // --- RÈGLE 4 : « Série : Épisode », « Série || Épisode » ---
            // Les guides récents séparent parfois par une double barre verticale :
            // « Un dîner presque parfait || Emission du 01 déc. 2026 ». Elle joue le même
            // rôle que les deux-points. Le caractère s'écrit en échappement : le fichier
            // source est en Windows-1252, où il n'existe pas.
            int idxColonSimple = work.IndexOf(" : ");
            int longueurSeparateur = 3;

            if (idxColonSimple <= 0)
            {
                int barre = work.IndexOf('\u2551');
                if (barre > 0)
                {
                    idxColonSimple = barre;
                    longueurSeparateur = 1;
                }
            }

            if (idxColonSimple > 0)
            {
                info.SeriesName  = work.Substring(0, idxColonSimple).Trim();
                info.EpisodeName = work.Substring(idxColonSimple + longueurSeparateur).Trim();

                int idxDashEp = info.EpisodeName.IndexOf(" - ");
                if (idxDashEp > 0)
                    info.EpisodeName = info.EpisodeName.Substring(0, idxDashEp).Trim();

                info.CleanTitle = info.SeriesName;
                return info;
            }

            // --- RÈGLE 5 : Film / Doc / Mag / autres ---
            // Le titre est conservé tel quel. L'ancienne version remplaçait tout
            // caractère absent d'une liste blanche par « ,  » : « 100% Mabrouk »
            // devenait « 100, Mabrouk » et « 6/7 LE MORNING RMC »
            // « 6, 7 LE MORNING RMC ». Cette conversion n'avait de sens que
            // du temps où les tirets servaient de séparateur, ce que la règle 3
            // traite désormais.
            string cleaned = Regex.Replace(work, @"\s{2,}", " ").Trim();

            info.CleanTitle = cleaned;
            info.SeriesName = "";
            info.EpisodeName = "";

            return info;
        }
    }
}