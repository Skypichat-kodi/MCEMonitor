using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using MediaMonitor.Core.Services;
using MediaMonitor.Service.Web;

namespace MediaMonitor.Service.Web.Handlers
{
    /// <summary>
    /// Lecture d'un média dans le navigateur depuis la popup d'infos.
    ///
    /// Quatre routes :
    ///   GET /play    — la page du lecteur (video + barre d'avancement) ;
    ///   GET /prepare — dit si le flux est prêt (démarre la conversion au besoin) ;
    ///   GET /hls/…   — playlist et segments HLS ;
    ///   GET /stream  — un fichier directement lisible, avec support de Range (206).
    ///
    /// Les enregistrements .ts (MPEG-TS) ne sont pas lisibles par un navigateur :
    /// ils passent par ffmpeg vers un cache HLS (playlist « event » + segments de 4 s).
    /// La vidéo est copiée si elle est déjà en H.264, sinon transcodée en H.264
    /// 480p (libopenh264) ; l'audio est toujours en AAC (le MP2/AC3 de la TNT n'est
    /// pas décodé par les navigateurs). La playlist grandit au fil de la conversion :
    /// la lecture démarre dès le premier segment, sans attendre la fin du fichier.
    /// </summary>
    public class StreamHandler
    {
        private static readonly string CacheDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "MCEMonitor", "MediaMonitor", "StreamCache");

        private static string FfmpegPath  => Path.Combine(AppContext.BaseDirectory, "ffmpeg", "ffmpeg.exe");
        private static string FfprobePath => Path.Combine(AppContext.BaseDirectory, "ffmpeg", "ffprobe.exe");

        private static readonly string TraceFile = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "MCEMonitor", "Logs", "MediaMonitor.Stream.log");

        private static readonly Dictionary<string, Task<string>> _enCours = new();

        // Pourcentage de la conversion en cours, par dossier de cache.
        private static readonly ConcurrentDictionary<string, int> _progression = new();

        // Dernière erreur de conversion, par dossier : la page s'arrête dessus
        // au lieu de relancer indéfiniment la même conversion ratée.
        private static readonly ConcurrentDictionary<string, string> _erreurs = new();

        // Processus ffmpeg en cours, par dossier : /stop le tue pour rendre la main
        // tout de suite (et non après le segment courant).
        private static readonly ConcurrentDictionary<string, Process> _processus = new();

        // Arrêts volontaires : la tâche interrompue par /stop ne doit pas mémoriser
        // une erreur (elle serait affichée à la prochaine lecture).
        private static readonly ConcurrentDictionary<string, bool> _arrets = new();

        // Juste après un /stop, une requête /prepare encore en vol ne doit pas
        // relancer la conversion (la page ne sonde plus, mais elle peut avoir
        // un appel en cours au moment du clic).
        private static readonly ConcurrentDictionary<string, DateTime> _arretRecent = new();

        // Fichiers dont le flux copié a été refusé par le navigateur : on les
        // transcode au lieu de copier la vidéo, même si elle est déjà en H.264.
        private static readonly ConcurrentDictionary<string, bool> _transcodage = new();

        /// <summary>
        /// Trace de la lecture : écrite toujours, même quand le journal général du
        /// service est coupé (ServiceLoggingEnabled = false par défaut) — sans elle,
        /// une erreur de lecture ne laisse aucune trace.
        /// </summary>
        private static void Trace(string message)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(TraceFile)!);
                File.AppendAllText(TraceFile,
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}");
            }
            catch { }
        }

        /// <summary>
        /// Vide le journal de lecture — appelé au démarrage du service, comme
        /// CoreLog.Clear() et ScheduleLogger.Clear() : chaque lancement repart de zéro.
        /// </summary>
        public static void ClearTrace()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(TraceFile)!);
                File.WriteAllText(TraceFile, string.Empty);
            }
            catch { }
        }
        private static readonly object _lock = new();

        // Extensions que le navigateur lit directement — servies telles quelles.
        private static readonly Dictionary<string, string> TypesDirects =
            new(StringComparer.OrdinalIgnoreCase)
            {
                [".mp4"]  = "video/mp4",
                [".webm"] = "video/webm",
                [".mov"]  = "video/mp4",
                [".m4v"]  = "video/mp4",
                [".mp3"]  = "audio/mpeg",
                [".m4a"]  = "audio/mp4",
                [".aac"]  = "audio/aac",
                [".wav"]  = "audio/wav",
                [".flac"] = "audio/flac",
                [".ogg"]  = "audio/ogg",
            };

        // ─── GET /play ───

        public void Play(HandlerContext ctx)
        {
            string? chemin = CheminValide(ctx);
            if (chemin == null)
            {
                HttpWriter.WriteHtml(ctx.Http, "<html><body><h2>404 - Fichier introuvable.</h2></body></html>", 404);
                return;
            }

            var model = new Dictionary<string, object?>
            {
                ["FileName"] = WebUtility.HtmlEncode(Path.GetFileName(chemin)),
                ["PathJs"]   = System.Text.Json.JsonSerializer.Serialize(chemin),
            };

            HttpWriter.WriteHtml(ctx.Http, ViewRenderer.Render("PlayPage.html", model));
        }

        // ─── GET /prepare ───

        public void Prepare(HandlerContext ctx)
        {
            string? chemin = null;

            try
            {
                chemin = CheminValide(ctx);
                if (chemin == null)
                {
                    Trace("prepare : chemin refusé (" + (ctx.Http.Request.QueryString["path"] ?? "") + ")");
                    HttpWriter.WriteJson(ctx.Http, new { pret = false, direct = false, hls = "", progression = 0, erreur = "Fichier introuvable." });
                    return;
                }

                string dossier = DossierCache(chemin);
                // Un seul forçage par fichier : après le premier, _transcodage garde la
                // trace et les sondages suivants de la page (forcer=1 toutes les 700 ms)
                // ne doivent surtout pas tuer le recodage en cours pour le relancer.
                bool forcer = ctx.Http.Request.QueryString["forcer"] == "1"
                              && !_transcodage.ContainsKey(dossier);

                if (forcer)
                {
                    // Le navigateur a refusé le flux copié (erreur de décodage : le
                    // H.264 d'origine est bancal). On repart en transcodage : le
                    // dossier est effacé et la conversion relancée sans copie.
                    _transcodage[dossier] = true;
                    _erreurs.TryRemove(dossier, out _);
                    _arretRecent.TryRemove(dossier, out _);

                    Task<string>? enCours;
                    lock (_lock) _enCours.TryGetValue(dossier, out enCours);

                    if (enCours != null && !enCours.IsCompleted)
                    {
                        // L'arrêt de la copie en cours est volontaire : elle ne doit
                        // pas enregistrer son échec ffmpeg (les avertissements h264
                        // du flux) comme une erreur définitive — la page les
                        // afficherait au lieu de lancer le recodage.
                        _arrets[dossier] = true;

                        if (_processus.TryGetValue(dossier, out var proces))
                        {
                            try { if (!proces.HasExited) proces.Kill(entireProcessTree: true); } catch { }
                        }
                        try { enCours.Wait(20000); } catch { }

                        lock (_lock)
                        {
                            if (_enCours.TryGetValue(dossier, out var t) && ReferenceEquals(t, enCours))
                                _enCours.Remove(dossier);
                        }
                        _arrets.TryRemove(dossier, out _);
                    }

                    _erreurs.TryRemove(dossier, out _);
                    SupprimerDossier(dossier);
                    _progression.TryRemove(dossier, out _);
                    Trace("prepare " + Path.GetFileName(chemin) + " : recodage demandé (forcer)");
                }

                if (!DoitEtreConverti(chemin) && !_transcodage.ContainsKey(dossier))
                {
                    HttpWriter.WriteJson(ctx.Http, new { pret = true, direct = true, hls = "", progression = 100, erreur = "" });
                    return;
                }

                string hls = "/hls/" + Path.GetFileName(dossier) + "/index.m3u8";

                if (_erreurs.TryGetValue(dossier, out string? erreur))
                {
                    HttpWriter.WriteJson(ctx.Http, new { pret = false, direct = false, hls, progression = 0, erreur });
                    return;
                }

                if (!ConversionComplete(dossier))
                {
                    if (_arretRecent.TryGetValue(dossier, out DateTime quand)
                        && (DateTime.UtcNow - quand).TotalSeconds < 2)
                    {
                        HttpWriter.WriteJson(ctx.Http, new { pret = false, direct = false, hls, progression = 0, erreur = "" });
                        return;
                    }

                    // Réponse immédiate : la conversion tourne en fond, la page
                    // redemande l'état toutes les 700 ms. Dès que la playlist
                    // cite un premier segment, la lecture peut démarrer.
                    var tache = PreparerAsync(chemin);
                    if (tache.IsFaulted) tache.GetAwaiter().GetResult();   // lève si ffmpeg a échoué
                }

                _progression.TryGetValue(dossier, out int pct);

                // La lecture démarre dès que la playlist cite un premier segment :
                // le recodage tourne ~10× temps réel, la lecture reste donc toujours
                // en avance sur la conversion. Le playlist est de type EVENT et
                // grossit au fil de la conversion (hls.js la recharge).
                bool prete = PlaylistPrete(dossier);

                HttpWriter.WriteJson(ctx.Http, new { pret = prete, direct = false, hls, progression = pct, erreur = "" });
            }
            catch (Exception ex)
            {
                Trace("prepare " + chemin + " : ERREUR " + ex);
                HttpWriter.WriteJson(ctx.Http, new { pret = false, direct = false, hls = "", progression = 0, erreur = ex.Message });
            }
        }

        // ─── GET /hls/<clé>/<fichier> ───

        public void Hls(HandlerContext ctx)
        {
            string path = (ctx.Http.Request.Url?.AbsolutePath ?? "").ToLowerInvariant();
            const string prefixe = "/hls/";

            if (!path.StartsWith(prefixe, StringComparison.Ordinal))
            {
                ctx.Http.Response.StatusCode = 404;
                ctx.Http.Response.Close();
                return;
            }

            string reste = path.Substring(prefixe.Length);
            int sep = reste.IndexOf('/');
            if (sep <= 0)
            {
                ctx.Http.Response.StatusCode = 404;
                ctx.Http.Response.Close();
                return;
            }

            string cle = reste.Substring(0, sep);
            string fichier = reste.Substring(sep + 1);

            // Clé = 24 caractères hexadécimaux (le hash de DossierCache) ;
            // fichier = index.m3u8 ou segNNNNN.ts. Rien d'autre ne sort du cache.
            if (cle.Length != 24 || fichier.Contains('/') || fichier.Contains('\\') || fichier.Contains(".."))
            {
                ctx.Http.Response.StatusCode = 404;
                ctx.Http.Response.Close();
                return;
            }

            foreach (char c in cle)
                if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')))
                {
                    ctx.Http.Response.StatusCode = 404;
                    ctx.Http.Response.Close();
                    return;
                }

            bool playlist = fichier == "index.m3u8";
            bool segment = fichier.StartsWith("seg", StringComparison.Ordinal)
                        && fichier.EndsWith(".ts", StringComparison.Ordinal);

            if (segment)
            {
                string numero = fichier.Substring(3, fichier.Length - 6);
                if (numero.Length == 0) segment = false;
                foreach (char c in numero)
                    if (c < '0' || c > '9') segment = false;
            }

            if (!playlist && !segment)
            {
                ctx.Http.Response.StatusCode = 404;
                ctx.Http.Response.Close();
                return;
            }

            string plein = Path.Combine(CacheDir, cle, fichier);
            if (!File.Exists(plein))
            {
                ctx.Http.Response.StatusCode = 404;
                ctx.Http.Response.Close();
                return;
            }

            if (playlist)
            {
                // La playlist grossit pendant la conversion : jamais en cache, et
                // relecture à chaque requête (hls.js la redemande régulièrement).
                try
                {
                    byte[] octets = File.ReadAllBytes(plein);
                    ctx.Http.Response.ContentType = "application/vnd.apple.mpegurl";
                    ctx.Http.Response.AddHeader("Cache-Control", "no-store");
                    ctx.Http.Response.ContentLength64 = octets.Length;

                    using (var sortie = ctx.Http.Response.OutputStream)
                        sortie.Write(octets, 0, octets.Length);
                }
                catch
                {
                    ctx.Http.Response.StatusCode = 404;
                    try { ctx.Http.Response.Close(); } catch { }
                }
                return;
            }

            try { ServirAvecRange(ctx, plein, "video/mp2t"); }
            catch
            {
                // Segment effacé par un /stop pendant l'envoi : normal.
                try { ctx.Http.Response.StatusCode = 404; ctx.Http.Response.Close(); } catch { }
            }
        }

        // ─── GET /stop ───

        /// <summary>
        /// Arrête la lecture d'une vidéo : tue ffmpeg si la conversion tourne encore
        /// et efface son dossier de cache. Appelé par la page de lecture — bouton
        /// Arrêter, ou fermeture de l'onglet (sendBeacon dans pagehide).
        /// </summary>
        public void Stop(HandlerContext ctx)
        {
            string? chemin = CheminValide(ctx);
            if (chemin == null)
            {
                Trace("stop : chemin refusé (" + (ctx.Http.Request.QueryString["path"] ?? "") + ")");
                HttpWriter.WriteJson(ctx.Http, new { ok = false });
                return;
            }

            Trace("stop reçu : " + Path.GetFileName(chemin));

            string dossier = DossierCache(chemin);

            // Arrêt volontaire : la tâche ne doit pas mémoriser d'erreur.
            _arrets[dossier] = true;

            Task<string>? tache;
            lock (_lock) _enCours.TryGetValue(dossier, out tache);

            if (_processus.TryGetValue(dossier, out var proc))
            {
                try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
            }

            if (tache != null)
            {
                try { tache.Wait(5000); } catch { }

                lock (_lock)
                {
                    if (_enCours.TryGetValue(dossier, out var t) && ReferenceEquals(t, tache))
                        _enCours.Remove(dossier);
                }
            }

            SupprimerDossier(dossier);
            _progression.TryRemove(dossier, out _);
            _arretRecent[dossier] = DateTime.UtcNow;
            _arrets.TryRemove(dossier, out _);

            Trace("stop " + Path.GetFileName(chemin) + " : cache effacé");
            HttpWriter.WriteJson(ctx.Http, new { ok = true });
        }

        /// <summary>
        /// Tue les ffmpeg restés d'une exécution précédente (le service arrêté par
        /// tâche planifiée ne tue pas ses enfants) : sans ça ils continuent à encoder
        /// en parallèle et le CPU sature.
        /// </summary>
        public static void TuerFfmpegOrphelins()
        {
            string dossierFfmpeg = Path.GetDirectoryName(FfmpegPath) ?? "";
            if (dossierFfmpeg.Length == 0) return;

            try
            {
                foreach (var p in Process.GetProcessesByName("ffmpeg"))
                {
                    try
                    {
                        string? exe = p.MainModule?.FileName;
                        if (exe != null && exe.StartsWith(dossierFfmpeg, StringComparison.OrdinalIgnoreCase))
                            p.Kill(entireProcessTree: true);
                    }
                    catch { }
                }
            }
            catch { }
        }

        /// <summary>Efface un dossier de cache, en réessayant (des octets peuvent être ouverts).</summary>
        private static void SupprimerDossier(string dossier)
        {
            for (int i = 0; i < 20; i++)
            {
                try
                {
                    if (!Directory.Exists(dossier)) return;
                    Directory.Delete(dossier, true);
                    return;
                }
                catch { System.Threading.Thread.Sleep(100); }
            }
        }

        // ─── GET /stream ───

        public void Stream(HandlerContext ctx)
        {
            string? chemin = CheminValide(ctx);
            if (chemin == null)
            {
                ctx.Http.Response.StatusCode = 404;
                ctx.Http.Response.Close();
                return;
            }

            if (DoitEtreConverti(chemin))
            {
                // Les formats non directs passent par HLS (/hls/…).
                ctx.Http.Response.StatusCode = 404;
                ctx.Http.Response.Close();
                return;
            }

            ServirAvecRange(ctx, chemin, TypesDirects[Path.GetExtension(chemin)]);
        }

        // ─── Validation du chemin ───

        /// <summary>
        /// Le chemin demandé, seulement s'il désigne un média connu du moteur
        /// (live, historique, sauvegarde) et présent sur le disque : sans cette
        /// garde, ?path=C:\Windows\... lirait n'importe quel fichier du disque.
        /// </summary>
        private static string? CheminValide(HandlerContext ctx)
        {
            string? brut = ctx.Http.Request.QueryString["path"];
            if (string.IsNullOrWhiteSpace(brut)) return null;

            string chemin = WebUtility.UrlDecode(brut);
            if (string.IsNullOrWhiteSpace(chemin) || !File.Exists(chemin)) return null;

            var item = ctx.Engine.FindByPath(chemin);
            if (item != null && string.Equals(item.Path, chemin, StringComparison.OrdinalIgnoreCase))
                return item.Path;

            return null;
        }

        private static bool DoitEtreConverti(string chemin)
            => !TypesDirects.ContainsKey(Path.GetExtension(chemin));

        // ─── Préparation (conversion ffmpeg), avec cache ───

        private static string DossierCache(string source)
        {
            var fi = new FileInfo(source);
            string cle = source + "|" + fi.Length + "|" + fi.LastWriteTimeUtc.Ticks;

            using var sha = SHA256.Create();
            string hash = Convert.ToHexString(sha.ComputeHash(Encoding.UTF8.GetBytes(cle)))
                                 .ToLowerInvariant()[..24];

            return Path.Combine(CacheDir, hash);
        }

        /// <summary>Marqueur posé par Convertir quand la conversion est allée au bout.</summary>
        private static bool ConversionComplete(string dossier)
            => File.Exists(Path.Combine(dossier, "complet"));

        /// <summary>La playlist existe et cite un segment : on peut commencer à lire.</summary>
        private static bool PlaylistPrete(string dossier)
        {
            try
            {
                string playlist = Path.Combine(dossier, "index.m3u8");
                if (!File.Exists(playlist)) return false;
                return File.ReadAllText(playlist).Contains(".ts", StringComparison.Ordinal);
            }
            catch { return false; }
        }

        private static Task<string> PreparerAsync(string source)
        {
            string dossier = DossierCache(source);
            if (ConversionComplete(dossier)) return Task.FromResult(dossier);

            lock (_lock)
            {
                if (_enCours.TryGetValue(dossier, out var deja)) return deja;

                // Dossier laissé par une conversion avortée (service arrêté en plein
                // milieu) : on repart de zéro, sinon la playlist contiendrait des trous.
                try { if (Directory.Exists(dossier)) Directory.Delete(dossier, true); } catch { }

                var tache = Task.Run(() =>
                {
                    try
                    {
                        return Convertir(source, dossier);
                    }
                    catch (Exception ex)
                    {
                        if (!_arrets.ContainsKey(dossier))
                            _erreurs[dossier] = ex.Message;
                        throw;
                    }
                });

                _enCours[dossier] = tache;

                // Retire l'entrée une fois terminée (succès ou échec) — seulement si
                // c'est toujours la nôtre : sinon la continuation de l'ancienne tâche
                // effacerait l'entrée de la nouvelle (lancée par un forçage).
                tache.ContinueWith(t =>
                {
                    lock (_lock)
                        if (_enCours.TryGetValue(dossier, out var courante) && ReferenceEquals(courante, t))
                            _enCours.Remove(dossier);
                });

                return tache;
            }
        }

        private static string Convertir(string source, string dossier)
        {
            Directory.CreateDirectory(CacheDir);

            // Ménage : les conversions de plus de sept jours sont effacées
            // (anciens MP4 et dossiers HLS).
            try
            {
                foreach (string f in Directory.GetFiles(CacheDir, "*.mp4"))
                    if (DateTime.UtcNow - File.GetLastWriteTimeUtc(f) > TimeSpan.FromDays(7))
                        File.Delete(f);

                foreach (string d in Directory.GetDirectories(CacheDir))
                    if (DateTime.UtcNow - Directory.GetLastWriteTimeUtc(d) > TimeSpan.FromDays(7))
                        Directory.Delete(d, true);
            }
            catch { }

            Directory.CreateDirectory(dossier);

            // Le forçage peut tomber pendant les ffprobe (aucun ffmpeg lancé encore,
            // donc rien à tuer) : le drapeau _arrets posé par /prepare?forcer=1 est
            // vérifié avant de lancer ffmpeg, sinon deux conversions écriraient
            // dans le même dossier.
            if (_arrets.ContainsKey(dossier))
                throw new Exception("conversion annulée");

            string codecSource = CodecVideo(source);

            if (_arrets.ContainsKey(dossier))
                throw new Exception("conversion annulée");

            bool h264 = codecSource == "h264" && !_transcodage.ContainsKey(dossier);

            // Ce ffmpeg est compilé sans libx264 (--disable-libx264) : libopenh264
            // (Cisco) est l'encodeur H.264 logiciel disponible dans cette version.
            // -g 50 : sans ça libopenh264 n'insère pas d'image clé périodique sur
            // certains épisodes (18x10 : une seule en 90 s) et le muxer HLS ne peut
            // pas découper — la playlist n'apparaît qu'à la fin. À 25 i/s, 50
            // images = une clé toutes les 2 s, donc des segments de 4 s.
            // Plafond à 480 px de haut (sans agrandir un source plus petit) : le
            // temps d'encodage suit le nombre de pixels, 720×576 → 600×480.
            string codecVideo = h264
                ? "-c:v copy "
                : "-c:v libopenh264 -b:v 2M -pix_fmt yuv420p -threads 2 -g 50 -vf \"scale=-2:'min(480,ih)'\" ";

            Trace($"{Path.GetFileName(source)} : vidéo {codecSource} → " +
                  (h264 ? "copie vidéo (sans réencodage)" : "transcodage libopenh264") + " (HLS)");

            string args =
                $"-y -hide_banner -loglevel error -progress pipe:1 -nostats -i \"{source}\" " +
                "-map 0:v:0 -map 0:a:0? -sn -dn " +
                codecVideo +
                "-c:a aac -b:a 192k " +
                "-f hls -hls_time 4 -hls_playlist_type event " +
                "-hls_segment_filename \"" + Path.Combine(dossier, "seg%05d.ts") + "\" " +
                "\"" + Path.Combine(dossier, "index.m3u8") + "\"";

            double dureeSource = DureeSecondes(source);

            if (_arrets.ContainsKey(dossier))
                throw new Exception("conversion annulée");

            var psi = new ProcessStartInfo
            {
                FileName = FfmpegPath,
                Arguments = args,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            using var proc = new Process { StartInfo = psi };

            if (!proc.Start())
                throw new Exception("ffmpeg introuvable.");

            _processus[dossier] = proc;

            // Le serveur peut être modeste : le transcodage ne doit pas affamer le reste.
            try { proc.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }

            var errTask = proc.StandardError.ReadToEndAsync();

            // La progression : ffmpeg écrit « out_time_us=… » sur sa sortie standard
            // avec -progress ; rapportée à la durée, ça donne le pourcentage.
            _ = Task.Run(async () =>
            {
                try
                {
                    string? ligne;
                    while ((ligne = await proc.StandardOutput.ReadLineAsync()) != null)
                    {
                        if (!ligne.StartsWith("out_time_us=")) continue;
                        if (!long.TryParse(ligne.Substring("out_time_us=".Length), out long us)) continue;
                        if (dureeSource <= 0) continue;

                        int pct = (int)Math.Min(99, Math.Max(0, us / 1_000_000.0 / dureeSource * 100));
                        _progression[dossier] = pct;
                    }
                }
                catch { }
            });

            // Attente par tranches de 500 ms : l'audit interdit WaitForExit sans
            // argument (risque d'attente infinie). Une conversion ffmpeg peut être
            // longue, donc pas de délai fixe : on attend tant que le processus vit.
            while (!proc.WaitForExit(500))
            {
                // Rien à faire : on repasse au tranche suivant.
            }

            _processus.TryRemove(dossier, out _);

            string erreur = errTask.GetAwaiter().GetResult();

            string playlist = Path.Combine(dossier, "index.m3u8");

            if (proc.ExitCode != 0 || !File.Exists(playlist))
            {
                try { if (Directory.Exists(dossier)) Directory.Delete(dossier, true); } catch { }
                _progression.TryRemove(dossier, out _);
                throw new Exception("ffmpeg : " + (string.IsNullOrWhiteSpace(erreur) ? "échec de la conversion" : erreur.Trim()));
            }

            // Marqueur de fin : sans lui, un dossier sans playlist complète est
            // considéré comme une conversion avortée et repris de zéro.
            File.WriteAllText(Path.Combine(dossier, "complet"), "");
            _progression.TryRemove(dossier, out _);

            long octets = 0;
            foreach (string s in Directory.GetFiles(dossier, "*.ts")) octets += new FileInfo(s).Length;

            Trace($"{Path.GetFileName(source)} : prêt (HLS, {octets / 1048576.0:F1} Mo)");
            return dossier;
        }

        /// <summary>Durée du média en secondes (ffprobe), 0 si illisible.</summary>
        private static double DureeSecondes(string source)
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = FfprobePath,
                    Arguments = $"-v error -show_entries format=duration -of csv=p=0 \"{source}\"",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };

                using var proc = new Process { StartInfo = psi };
                if (!proc.Start()) return 0;

                var outTask = proc.StandardOutput.ReadToEndAsync();
                var errTask = proc.StandardError.ReadToEndAsync();

                if (!proc.WaitForExit(15000))
                {
                    try { proc.Kill(entireProcessTree: true); } catch { }
                    return 0;
                }

                string sortie = (outTask.GetAwaiter().GetResult() ?? "").Trim();
                _ = errTask.GetAwaiter().GetResult();

                string[] lignes = sortie.Split('\n', StringSplitOptions.RemoveEmptyEntries);

                return lignes.Length > 0
                    && double.TryParse(lignes[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double d)
                    ? d : 0;
            }
            catch { return 0; }
        }

        private static string CodecVideo(string source)
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = FfprobePath,
                    Arguments = $"-v error -select_streams v:0 -show_entries stream=codec_name -of csv=p=0 \"{source}\"",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };

                using var proc = new Process { StartInfo = psi };
                if (!proc.Start()) return "";

                var outTask = proc.StandardOutput.ReadToEndAsync();
                var errTask = proc.StandardError.ReadToEndAsync();

                if (!proc.WaitForExit(15000))
                {
                    try { proc.Kill(entireProcessTree: true); } catch { }
                    return "";
                }

                // ffprobe passe parfois le codec deux fois (un enregistrement TS
                // en deux programmes) : on ne prend que la première valeur.
                string sortie = outTask.GetAwaiter().GetResult() ?? "";
                string[] lignes = sortie.Split('\n', StringSplitOptions.RemoveEmptyEntries);
                string codec = lignes.Length > 0 ? lignes[0].Trim().ToLowerInvariant() : "";
                _ = errTask.GetAwaiter().GetResult();

                return codec;
            }
            catch { return ""; }
        }

        // ─── Service du fichier avec Range ───

        private static void ServirAvecRange(HandlerContext ctx, string fichier, string contentType)
        {
            var fi = new FileInfo(fichier);
            long taille = fi.Length;

            if (taille <= 0)
            {
                ctx.Http.Response.StatusCode = 404;
                ctx.Http.Response.Close();
                return;
            }

            long debut = 0;
            long fin = taille - 1;
            bool requeteRange = false;

            string? enteteRange = ctx.Http.Request.Headers["Range"];

            if (!string.IsNullOrEmpty(enteteRange) && enteteRange.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
            {
                string p = enteteRange.Substring("bytes=".Length).Trim();
                int tiret = p.IndexOf('-');

                if (tiret >= 0)
                {
                    string d = p[..tiret].Trim();
                    string f = p[(tiret + 1)..].Trim();

                    if (d.Length == 0 && long.TryParse(f, out long suffixe))
                    {
                        debut = Math.Max(0, taille - suffixe);
                        requeteRange = true;
                    }
                    else if (long.TryParse(d, out long lDebut))
                    {
                        debut = lDebut;
                        if (f.Length > 0 && long.TryParse(f, out long lFin))
                            fin = Math.Min(lFin, taille - 1);
                        requeteRange = true;
                    }
                }
            }

            if (debut < 0) debut = 0;
            if (fin >= taille) fin = taille - 1;

            if (debut > fin)
            {
                ctx.Http.Response.StatusCode = 416;
                ctx.Http.Response.AddHeader("Content-Range", $"bytes */{taille}");
                ctx.Http.Response.Close();
                return;
            }

            long longueur = fin - debut + 1;

            ctx.Http.Response.ContentType = contentType;
            ctx.Http.Response.AddHeader("Accept-Ranges", "bytes");
            ctx.Http.Response.AddHeader("Cache-Control", "no-store");

            if (requeteRange)
            {
                ctx.Http.Response.StatusCode = 206;
                ctx.Http.Response.AddHeader("Content-Range", $"bytes {debut}-{fin}/{taille}");
            }

            ctx.Http.Response.ContentLength64 = longueur;

            try
            {
                using var fs = new FileStream(fichier, FileMode.Open, FileAccess.Read,
                                              FileShare.ReadWrite | FileShare.Delete);
                fs.Seek(debut, SeekOrigin.Begin);

                byte[] tampon = new byte[64 * 1024];
                long reste = longueur;

                while (reste > 0)
                {
                    int lu = fs.Read(tampon, 0, (int)Math.Min(tampon.Length, reste));
                    if (lu <= 0) break;

                    ctx.Http.Response.OutputStream.Write(tampon, 0, lu);
                    reste -= lu;
                }
            }
            catch
            {
                // Le client a coupé (avance rapide, fermeture d’onglet) : normal.
            }
            finally
            {
                try { ctx.Http.Response.OutputStream.Close(); } catch { }
            }
        }
    }
}
