using System;
using System.Linq;

namespace NetMonitor.Service.Services
{
    /// <summary>
    /// La seule façon de comparer un nom à une liste de motifs.
    ///
    /// NetMonitor en comptait trois, avec trois comportements : le moteur retirait
    /// l'extension et cherchait le mot dans la chaîne, le calculateur exigeait un
    /// domaine exact, et le service des scanners interrogeait le nom inverse. Une
    /// même IP pouvait donc être reconnue ici et pas là — c'est ainsi qu'une sonde
    /// ONYPHE, pourtant whitelistée, s'est retrouvée bloquée par le pare-feu.
    ///
    /// Deux règles, et une seule différence entre les listes :
    ///
    ///   - <b>domaine</b> : « onyphe.com » reconnaît « onyphe.com » et
    ///     « wheeler.probe.onyphe.com », rien d'autre. C'est la règle de tous les
    ///     motifs, et la seule qui vaille pour une liste de confiance : appliquée
    ///     sans rigueur, elle blanchissait tout client Google dont l'ISP s'écrit
    ///     « Google LLC » ;
    ///
    ///   - <b>nom de fournisseur</b> : réservé aux scanners, sur demande explicite
    ///     (<c>accepterNomDeFournisseur</c>). « onyphe.com » y reconnaît
    ///     « ONYPHE SAS », parce qu'une sonde se présente rarement avec son domaine
    ///     dans le champ ISP.
    ///
    /// Ce fichier a été posé seul, sans être branché sur les appelants existants :
    /// ils s'y raccorderont une étape à la fois, tests à l'appui.
    /// </summary>
    public static class PatternMatcher
    {
        /// <summary>
        /// Le motif répond-il à cette valeur ?
        /// </summary>
        /// <param name="valeur">Nom d'hôte, ISP, organisation, texte libre.</param>
        /// <param name="motifs">Liste configurée : SafePatterns, ScannerPatterns…</param>
        /// <param name="accepterNomDeFournisseur">
        /// Autorise le rapprochement sur le nom du fournisseur. À réserver aux scanners.
        /// </param>
        public static bool Matches(string? valeur, string[]? motifs, bool accepterNomDeFournisseur = false)
        {
            if (string.IsNullOrWhiteSpace(valeur)) return false;
            if (motifs == null || motifs.Length == 0) return false;

            string candidat = valeur.Trim().ToLowerInvariant();

            // Pour le rapprochement par nom, les raisons sociales s'écrivent avec des
            // espaces et des virgules : « The Shadowserver Foundation, Inc. ».
            string candidatCompact = candidat.Replace(" ", "").Replace(",", "");

            foreach (var motif in motifs)
            {
                if (string.IsNullOrWhiteSpace(motif)) continue;
                string m = motif.Trim().ToLowerInvariant();

                // « *.infrawat.ch » : le domaine et ses sous-domaines. Le commentaire
                // d'origine de SeverityScorer promettait « le sous-domaine uniquement »,
                // mais son code acceptait aussi le domaine nu — on garde le code.
                if (m.StartsWith("*.", StringComparison.Ordinal))
                {
                    string suffixe = m.Substring(2);
                    if (candidat == suffixe || candidat.EndsWith("." + suffixe, StringComparison.Ordinal))
                        return true;
                    continue;
                }

                // Règle commune : le domaine exact, ou un sous-domaine.
                if (candidat == m || candidat.EndsWith("." + m, StringComparison.Ordinal))
                    return true;

                if (!accepterNomDeFournisseur) continue;

                // Règle des scanners : le nom, privé de son extension, doit apparaître
                // dans la valeur. Quatre caractères minimum, sinon n'importe quel ISP
                // s'accrocherait au premier motif venu.
                string sansExtension = RetirerExtension(m);
                if (sansExtension.Length >= 4
                    && candidatCompact.Contains(sansExtension, StringComparison.Ordinal))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// Le motif répond-il à l'une de ces valeurs ? L'ordre n'a pas d'importance :
        /// la première correspondance suffit.
        /// </summary>
        public static bool MatchesAny(string?[] valeurs, string[]? motifs, bool accepterNomDeFournisseur = false)
        {
            if (valeurs == null) return false;

            foreach (var valeur in valeurs)
                if (Matches(valeur, motifs, accepterNomDeFournisseur))
                    return true;

            return false;
        }

        /// <summary>
        /// Retire l'extension d'un motif : « onyphe.com » → « onyphe ».
        /// Liste volontairement courte : deviner un domaine à deux niveaux
        /// (« .co.uk ») demanderait une table publique de suffixes, hors de propos ici.
        /// </summary>
        private static string RetirerExtension(string motif) => motif
            .Replace(".com", "").Replace(".net", "").Replace(".org", "")
            .Replace(".io",  "").Replace(".ch",  "").Replace(".eu",  "")
            .Replace(".fr",  "").Replace(".de",  "");
    }
}
