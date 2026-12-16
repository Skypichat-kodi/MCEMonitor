using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace MCEMonitor.UI
{
    /// <summary>
    /// Cherche la dernière version publiée sur GitHub, et la télécharge.
    ///
    /// Le dépôt est public : aucun jeton n'est nécessaire. Une seule requête par
    /// lancement, et seulement si « recevoir les mises à jour automatiquement » est
    /// coché — le réglage vit dans maj-ui.config, même dossier que theme-ui.config.
    /// </summary>
    internal static class GestionnaireMaj
    {
        private const string Depot   = "Skypichat-kodi/MCEMonitor";
        private const string ApiLast = "https://api.github.com/repos/" + Depot + "/releases/latest";

        private static readonly string CheminConfig = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "MCEMonitor",
            "maj-ui.config");

        // Un seul client pour l'API et pour le fichier : le délai couvre un gros
        // installeur sur une ligne lente. La recherche, elle, est bornée à part.
        private static readonly HttpClient Http = CreerClient();

        private static HttpClient CreerClient()
        {
            var client = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };

            // GitHub refuse une requête sans User-Agent.
            client.DefaultRequestHeaders.UserAgent.ParseAdd("MCEMonitor");
            client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            return client;
        }

        // ─── Réglage ───

        /// <summary>Case cochée par défaut : un fichier absent vaut « oui ».</summary>
        public static bool ReceptionAuto()
        {
            try
            {
                if (File.Exists(CheminConfig))
                    return !File.ReadAllText(CheminConfig).Trim()
                                .Equals("false", StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                // Fichier illisible : on garde le défaut.
            }

            return true;
        }

        public static bool EnregistrerReceptionAuto(bool actif)
        {
            try
            {
                string? dossier = Path.GetDirectoryName(CheminConfig);
                if (!string.IsNullOrEmpty(dossier))
                    Directory.CreateDirectory(dossier);

                File.WriteAllText(CheminConfig, actif ? "true" : "false");
                return true;
            }
            catch
            {
                return false;
            }
        }

        // ─── Version ───

        /// <summary>« 3.5.7 » — le numéro seul, sans commit ni suffixe GitVersion.</summary>
        public static string VersionAffichable()
        {
            string complete = Assembly.GetExecutingAssembly()
                .GetCustomAttributes(typeof(AssemblyInformationalVersionAttribute), false)
                .OfType<AssemblyInformationalVersionAttribute>()
                .FirstOrDefault()?.InformationalVersion ?? "";

            return complete.Split('+')[0].Split('-')[0];
        }

        private static bool EstPlusRecente(string candidate, string actuelle)
            => Version.TryParse(candidate, out var v1)
            && Version.TryParse(actuelle, out var v2)
            && v1 > v2;

        // ─── Ce que la mise à jour propose ───

        public sealed class MajInfo
        {
            public string Version        { get; set; } = "";
            public string InstalleurUrl  { get; set; } = "";
            public string PageRelease    { get; set; } = "";
            public bool   ApkDisponible  { get; set; }
        }

        /// <summary>
        /// Dernière publication, si elle est plus récente que la version installée.
        /// Retourne null s'il n'y a rien de nouveau — ou si GitHub ne répond pas.
        /// </summary>
        public static async Task<MajInfo?> ChercherAsync(string versionActuelle, bool forcer = false)
        {
            try
            {
                using var delai   = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                using var reponse = await Http.GetAsync(ApiLast, delai.Token);

                if (!reponse.IsSuccessStatusCode)
                    return null;

                using var doc  = JsonDocument.Parse(await reponse.Content.ReadAsStringAsync(delai.Token));
                var racine     = doc.RootElement;

                string tag     = racine.TryGetProperty("tag_name", out var t) ? t.GetString() ?? "" : "";
                string version = tag.TrimStart('v', 'V');

                if (!forcer && !EstPlusRecente(version, versionActuelle))
                    return null;

                var info = new MajInfo
                {
                    Version     = version,
                    PageRelease = racine.TryGetProperty("html_url", out var h) ? h.GetString() ?? "" : ""
                };

                if (racine.TryGetProperty("assets", out var assets))
                {
                    foreach (var actif in assets.EnumerateArray())
                    {
                        string nom = actif.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                        string url = actif.TryGetProperty("browser_download_url", out var u) ? u.GetString() ?? "" : "";

                        if (nom.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                            info.InstalleurUrl = url;
                        else if (nom.EndsWith(".apk", StringComparison.OrdinalIgnoreCase))
                            info.ApkDisponible = true;
                    }
                }

                // Sans installeur, il n'y a rien à proposer : la popup n'aurait pas de bouton.
                return string.IsNullOrEmpty(info.InstalleurUrl) ? null : info;
            }
            catch
            {
                return null;
            }
        }

        // ─── Téléchargement ───

        public static async Task TelechargerAsync(
            string url, string destination,
            IProgress<double> progression, CancellationToken annulation)
        {
            using var reponse = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, annulation);
            reponse.EnsureSuccessStatusCode();

            long total = reponse.Content.Headers.ContentLength ?? -1;

            await using var source  = await reponse.Content.ReadAsStreamAsync(annulation);
            await using var fichier = File.Create(destination);

            var tampon = new byte[81920];
            long lus = 0;
            int n;

            while ((n = await source.ReadAsync(tampon, annulation)) > 0)
            {
                await fichier.WriteAsync(tampon.AsMemory(0, n), annulation);
                lus += n;

                if (total > 0)
                    progression.Report((double)lus / total);
            }

            progression.Report(1.0);
        }
    }
}
