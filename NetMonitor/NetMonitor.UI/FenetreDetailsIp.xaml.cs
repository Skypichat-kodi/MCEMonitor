using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MCEMonitor.Languages;

namespace NetMonitor.UI
{
    /// <summary>
    /// La fiche « + » : tout ce que NetMonitor sait d'une adresse IP, réuni en un
    /// seul endroit — blocage, tentatives, activité, géolocalisation, listes.
    ///
    /// Les sections vides sont omises : une IP jamais bloquée n'affiche pas
    /// « Bloquée : non » suivi de six tirets.
    /// </summary>
    public partial class FenetreDetailsIp : Window
    {
        private IpDetailsDto _d;
        private DispatcherTimer? _minuteurAs;
        private bool _asDelaiDepasse;

        public FenetreDetailsIp(IpDetailsDto d)
        {
            InitializeComponent();

            _d = d;

            TexteTitre.Text = string.Format(
                LanguageManager.Get("Détail de l'adresse {0}") ?? "Détail de l'adresse {0}", d.Ip);

            // Le pays en grand à gauche, le globe à droite.
            TextePays.Text = string.IsNullOrWhiteSpace(d.Pays)
                ? (LanguageManager.Get("Pays inconnu") ?? "Pays inconnu")
                : d.Pays;

            TexteVille.Text = string.IsNullOrWhiteSpace(d.Ville)
                ? (d.CodePays ?? "")
                : $"{d.Ville} ({d.CodePays})";

            string severiteMax = PlusGrave(_d.SeveriteBloquee, _d.DerniereSeverite);

            Globe.CentrerSur(d.CodePays, d.Pays, severiteMax);
            Carte.Definir(d.CodePays, d.Pays, severiteMax);

            AppliquerIpsum(d.IpsumNiveau);
            var voies = (d.Voies != null && d.Voies.Count > 0)
                ? d.Voies
                : (string.IsNullOrWhiteSpace(d.Voie) ? new List<string>() : new List<string> { d.Voie });
            AppliquerVoies(voies, severiteMax);
            AppliquerFond();
            AppliquerOrigine();

            Construire();
            DemarrerAttenteAs();
        }

        // ─── Le logo IPsum au-dessus du pays ───

        /// <summary>
        /// Le logo IPsum coloré selon le niveau de l'adresse — le nombre de listes
        /// noires où elle figure : 7 et plus rouge, 5-6 orange, sinon vert.
        /// </summary>
        private void AppliquerIpsum(int niveau)
        {
            string fichier = niveau >= 7 ? "ipsum-critical.png"
                           : niveau >= 5 ? "ipsum-warning.png"
                           : "ipsum-ok.png";

            LogoIpsum.Source = new BitmapImage(
                new Uri($"pack://application:,,,/Resources/Icons/{fichier}"));

            LogoIpsum.ToolTip = niveau > 0
                ? $"IPsum : niveau {niveau} / 10"
                : "IPsum : absente des listes";
        }

        /// <summary>
        /// Les logos des voies de capture qui ont vu l'adresse — ETW (connexion
        /// établie) et/ou WinDivert (paquet brut) — teintés par la sévérité comme le
        /// fond de la fiche. Les deux s'affichent quand l'IP a été vue par les deux.
        /// </summary>
        private void AppliquerVoies(List<string>? voies, string? severite)
        {
            string ton = severite switch
            {
                "Critical" => "critical",
                "High"     => "critical",
                "Warning"  => "warning",
                "Info"     => "warning",
                "ToCheck"  => "warning",
                _          => "ok"
            };

            bool etw = voies != null && voies.Any(v => string.Equals(v, "ETW", StringComparison.OrdinalIgnoreCase));
            bool wd  = voies != null && voies.Any(v => string.Equals(v, "WinDivert", StringComparison.OrdinalIgnoreCase));

            AppliquerLogoVoie(LogoVoieEtw, etw, "etw", "ETW", ton);
            AppliquerLogoVoie(LogoVoieWinDivert, wd, "windivert", "WinDivert", ton);
        }

        private static void AppliquerLogoVoie(Image image, bool visible, string prefixe, string libelle, string ton)
        {
            if (!visible)
            {
                image.Visibility = Visibility.Collapsed;
                return;
            }

            image.Source = new BitmapImage(
                new Uri($"pack://application:,,,/Resources/Icons/{prefixe}-{ton}.png"));
            image.ToolTip = $"Voie : {libelle}";
            image.Visibility = Visibility.Visible;
        }

        // ─── L'AS arrive après coup ───

        /// <summary>
        /// La résolution de l'AS part côté service à la première ouverture de la
        /// fiche : sans ce minuteur, il fallait refermer et rouvrir la popup pour
        /// voir l'arbre. On redemande la fiche toutes les 700 ms, et la section
        /// se pose dès que RIPE Stat a répondu — sans rien refermer.
        /// </summary>
        private void DemarrerAttenteAs()
        {
            if (_d.As != null) return;

            int essais = 0;

            _minuteurAs = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
            _minuteurAs.Tick += async (_, _) =>
            {
                essais++;

                // 15 secondes par défaut (21 essais) : au-delà, RIPE Stat ne répondra
                // plus — on l'écrit plutôt que de laisser tourner le sablier.
                if (essais > 21)
                {
                    _minuteurAs?.Stop();
                    _asDelaiDepasse = true;
                    Construire();
                    return;
                }

                try
                {
                    var frais = await NetMonitorIpcClient.GetIpDetailsAsync(_d.Ip);
                    if (frais?.As == null) return;

                    _minuteurAs?.Stop();
                    _d = frais;
                    Construire();
                }
                catch { /* on réessaiera au prochain tic */ }
            };

            Closed += (_, _) => _minuteurAs?.Stop();
            _minuteurAs.Start();
        }

        // ─── Bandeau d'origine ───

        /// <summary>
        /// L'en-tête prend la couleur du badge « Origine » du tableau — violet pour
        /// un scanner, rouge sombre pour la liste noire, bleu Microsoft… — et écrit
        /// le type d'origine en gras à droite, avant la croix.
        /// </summary>
        private void AppliquerOrigine()
        {
            string origine = (_d.Origine ?? "").Trim();

            Color couleur;
            Color encre;
            string libelle;

            switch (origine)
            {
                case "Scanner":    couleur = Color.FromRgb(0xA8, 0x55, 0xF7); encre = Colors.White; libelle = "Scanner";    break;
                case "Crawler":    couleur = Color.FromRgb(0x1E, 0x88, 0xE5); encre = Colors.White; libelle = "Crawler";    break;
                case "Bot":        couleur = Color.FromRgb(0x5B, 0xC0, 0xEB); encre = Colors.Black; libelle = "Bot";        break;
                case "Microsoft":  couleur = Color.FromRgb(0x00, 0x78, 0xD4); encre = Colors.White; libelle = "Microsoft";  break;
                case "Blacklist":  couleur = Color.FromRgb(0x8B, 0x00, 0x00); encre = Colors.White; libelle = "Blacklist";  break;
                case "Whitelist":  couleur = Colors.White;                    encre = Colors.Black; libelle = "Whitelist";  break;
                case "Cloudflare": couleur = Color.FromRgb(0xF6, 0x82, 0x1F); encre = Colors.White; libelle = "Cloudflare"; break;
                case "Local":      couleur = Color.FromRgb(0x60, 0x7D, 0x8B); encre = Colors.White; libelle = "Local";      break;
                default:
                    couleur = Color.FromRgb(0x5A, 0x5A, 0x5E);
                    encre   = Color.FromRgb(0xF0, 0xF0, 0xF0);
                    libelle = LanguageManager.Get("Inconnu") ?? "Inconnu";
                    break;
            }

            BandeauEntete.Background = new SolidColorBrush(couleur);

            // Texte et icône du titre : blancs sur fond sombre, noirs sur fond clair
            // (le bleu clair de Bot et le blanc de Whitelist).
            var pinceauEncre = new SolidColorBrush(encre);
            TexteTitre.Foreground   = pinceauEncre;
            IconeEntete.Foreground  = pinceauEncre;
            TexteOrigine.Foreground = pinceauEncre;
            TexteOrigine.Text       = libelle.ToUpperInvariant();
            BoutonCroix.Foreground  = pinceauEncre;
        }

        // ─── Fond de la popup selon la sévérité ───

        /// <summary>
        /// Un dégradé vertical, du haut teinté au bas couleur du fond : vert pour une
        /// adresse sûre, orange pour un avertissement, rouge pour du critique.
        /// La teinte reste sombre — c'est un fond de fenêtre, pas un panneau d'alerte.
        /// </summary>
        private void AppliquerFond()
        {
            string severite = PlusGrave(_d.SeveriteBloquee, _d.DerniereSeverite);

            // Aucune sévérité connue : on ne teinte rien, plutôt que de mentir
            // avec un vert qui laisserait croire à une adresse sûre.
            if (severite.Length == 0) return;

            // En thème clair, les teintes sombres du fond faisaient un voile noir sur
            // la fiche : on passe sur des teintes pastel.
            bool themeClair = GestionnaireTheme.ThemeChoisi() == GestionnaireTheme.Clair;

            Color haut = severite switch
            {
                "Critical" => themeClair ? Color.FromRgb(0xF5, 0xD3, 0xD3) : Color.FromRgb(0x4A, 0x16, 0x1B),
                "High"     => themeClair ? Color.FromRgb(0xF7, 0xDD, 0xCC) : Color.FromRgb(0x4A, 0x22, 0x16),
                "Warning"  => themeClair ? Color.FromRgb(0xF7, 0xE8, 0xC8) : Color.FromRgb(0x4A, 0x35, 0x12),
                "Info"     => themeClair ? Color.FromRgb(0xF0, 0xEC, 0xCB) : Color.FromRgb(0x3A, 0x35, 0x1A),
                "ToCheck"  => themeClair ? Color.FromRgb(0xF0, 0xEC, 0xCB) : Color.FromRgb(0x3A, 0x35, 0x1A),
                _          => themeClair ? Color.FromRgb(0xD6, 0xEA, 0xD6) : Color.FromRgb(0x14, 0x3A, 0x25),
            };

            Color bas = (Ressource("Fond", Brushes.Black) as SolidColorBrush)?.Color
                        ?? Color.FromRgb(0x1E, 0x1E, 0x1E);

            var degrade = new LinearGradientBrush
            {
                StartPoint = new Point(0.5, 0),
                EndPoint   = new Point(0.5, 1)
            };
            degrade.GradientStops.Add(new GradientStop(haut, 0));
            degrade.GradientStops.Add(new GradientStop(bas, 1));

            FondDegrade.Background = degrade;
        }

        private static string PlusGrave(string? a, string? b)
            => Rang(a) >= Rang(b) ? (a ?? "") : (b ?? "");

        private static int Rang(string? severite) => severite switch
        {
            "Critical"    => 6,
            "High"        => 5,
            "Warning"     => 4,
            "Info"        => 3,
            "ToCheck"     => 2,
            "Safe"        => 1,
            "Whitelisted" => 1,
            "Trusted"     => 1,
            "Bot"         => 1,
            "Crawler"     => 1,
            _             => 0,
        };

        // ─── Construction de la fiche ───

        private void Construire()
        {
            Contenu.Children.Clear();

            // Réseau (AS) — en premier, juste sous le globe
            AjouterSectionAs();

            // Blocage
            AjouterSection("Blocage", "\uE72E", new (string, string?)[]
            {
                ("État",            _d.EstBloquee ? "Bloquée" : "Non bloquée"),
                ("Bloquée le",      Date(_d.BloqueeLe)),
                ("Par",             _d.BloquePar),
                ("Sévérité",        _d.SeveriteBloquee),
                ("Origine",         _d.OrigineBloquee),
                ("Raison",          _d.RaisonBlocage),
                ("Détails",         _d.DetailsBlocage),
                ("Sévérité manuelle", _d.SeveriteManuelle),
                ("Forcée le",       Date(_d.SeveriteManuelleLe)),
            });

            // Tentatives après blocage
            if (_d.Tentatives > 0)
            {
                AjouterSection("Tentatives sur l'IP bloquée", "\uE7BA", new (string, string?)[]
                {
                    ("Nombre",          _d.Tentatives.ToString()),
                    ("Première",        Date(_d.PremiereTentative)),
                    ("Dernière",        Date(_d.DerniereTentative)),
                });
            }

            // Activité
            AjouterSection("Activité", "\uE81C", new (string, string?)[]
            {
                ("Alertes dans l'historique", _d.NombreAlertes.ToString()),
                ("Encore actives",            _d.NombreActives.ToString()),
                ("Alertes ignorées",          _d.NombreIgnorees.ToString()),
                ("Première vue",              Date(_d.PremiereVue)),
                ("Dernière vue",              Date(_d.DerniereVue)),
                ("Dernière sévérité",         _d.DerniereSeverite),
                ("Dernier détecteur",         _d.DernierDetecteur),
                ("Dernière raison",           _d.DerniereRaison),
            });

            // Connexion observée : ports et processus
            string? portsDistants = _d.PortsDistants is { Count: > 0 }
                ? string.Join(", ", _d.PortsDistants)
                : null;

            string? portsLocaux = _d.PortsLocaux is { Count: > 0 }
                ? string.Join(", ", _d.PortsLocaux)
                : null;

            AjouterSection("Connexion", "\uE968", new (string, string?)[]
            {
                ("Sens",          _d.DerniereVue.HasValue || _d.EstBloquee
                                      ? (_d.EstSortant
                                            ? (_d.EstReponse ? "Sortant — réponse à une connexion entrante" : "Sortant")
                                            : "Entrant")
                                      : null),
                ("Port distant",  _d.DernierPortDistant > 0 ? _d.DernierPortDistant.ToString() : null),
                ("Port local",    _d.DernierPortLocal   > 0 ? _d.DernierPortLocal.ToString()   : null),
                ("Ports distants vus", portsDistants),
                ("Ports locaux vus",   portsLocaux),
                ("Processus",     _d.Processus is { Count: > 0 } ? string.Join(", ", _d.Processus) : null),
                ("Chemin",        _d.CheminProcessus),
                ("PID",           _d.Pid > 0 ? _d.Pid.ToString() : null),
            });

            // Géolocalisation
            string pays = _d.Pays is { Length: > 0 }
                ? _d.CodePays is { Length: > 0 } ? $"{_d.Pays} ({_d.CodePays})" : _d.Pays
                : "";

            AjouterSection("Géolocalisation", "\uE774", new (string, string?)[]
            {
                ("Pays",           pays),
                ("Ville",          _d.Ville),
                ("FAI",            _d.Fai),
                ("Organisation",   _d.Organisation),
                ("Nom inverse",    _d.NomInverse),
                ("Résolu le",      Date(_d.ResoluLe)),
            });

            // Listes et confiance
            var listes = new List<(string, string?, Brush?)>();

            if (_d.Listes != null)
                foreach (var l in _d.Listes)
                {
                    if (!string.IsNullOrWhiteSpace(l.Libelle))
                        listes.Add((l.Nom, l.Libelle, CouleurTon(l.Ton)));
                    else
                        listes.Add((l.Nom, l.Presente ? "✔ oui" : "✗ non", null));
                }

            listes.Add(("Scanner connu", _d.EstScannerConnu ? "✔ oui" : "✗ non", null));
            listes.Add(("Marquée Safe manuellement", _d.SafeManuel ? "✔ oui" : "✗ non", null));

            AjouterSection("Listes et confiance", "\uE8FD", listes.ToArray());
        }

        private static Brush CouleurTon(string? ton)
        {
            Color c = ton switch
            {
                "critical" => Color.FromRgb(0xFF, 0x63, 0x47),
                "warning"  => Color.FromRgb(0xFF, 0xB9, 0x00),
                "ok"       => Color.FromRgb(0x6C, 0xCB, 0x5F),
                _          => Color.FromRgb(0x88, 0x88, 0x88),
            };
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        private void AjouterSection(string titre, string icone, (string libelle, string? valeur)[] lignes)
            => AjouterSection(titre, icone, lignes.Select(l => (l.libelle, l.valeur, (Brush?)null)).ToArray());

        private void AjouterSection(string titre, string icone, (string libelle, string? valeur, Brush? couleur)[] lignes)
        {
            var retenues = lignes.Where(l => !string.IsNullOrWhiteSpace(l.valeur)).ToList();
            if (retenues.Count == 0) return;

            AjouterEntete(titre, icone);

            var grille = new Grid { Margin = new Thickness(0, 0, 0, 4) };
            grille.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
            grille.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            for (int i = 0; i < retenues.Count; i++)
            {
                grille.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

                var libelle = new TextBlock
                {
                    Text = retenues[i].libelle,
                    Foreground = Ressource("TexteSecondaire", Brushes.Gray),
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 0, 8, 3)
                };
                Grid.SetRow(libelle, i);
                Grid.SetColumn(libelle, 0);
                grille.Children.Add(libelle);

                var valeur = new TextBlock
                {
                    Text = retenues[i].valeur,
                    Foreground = retenues[i].couleur ?? Ressource("Texte", Brushes.White),
                    FontSize = 12.5,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 0, 0, 3)
                };
                Grid.SetRow(valeur, i);
                Grid.SetColumn(valeur, 1);
                grille.Children.Add(valeur);
            }

            Contenu.Children.Add(grille);
        }

        /// <summary>
        /// Le filet et le titre d'une section — partagés par les fiches à lignes
        /// et par l'arbre du réseau.
        /// </summary>
        private void AjouterEntete(string titre, string icone)
        {
            // Un filet discret entre deux sections : la liste respire, et l'œil sait
            // où finit une rubrique. Pas de trait avant la première.
            if (Contenu.Children.Count > 0)
            {
                Contenu.Children.Add(new Border
                {
                    Height = 1,
                    Background = Ressource("Bordure", Brushes.DimGray),
                    Margin = new Thickness(0, 12, 0, 2)
                });
            }

            var entete = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 12, 0, 6)
            };

            entete.Children.Add(new TextBlock
            {
                Text = icone,
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = 13,
                Foreground = Ressource("Accent", Brushes.DeepSkyBlue),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            });

            entete.Children.Add(new TextBlock
            {
                Text = titre.ToUpperInvariant(),
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = Ressource("Accent", Brushes.DeepSkyBlue),
                VerticalAlignment = VerticalAlignment.Center
            });

            Contenu.Children.Add(entete);
        }

        // ─── Le réseau (AS) et son arbre de voisins ───

        /// <summary>
        /// L'AS de l'adresse et ses voisins de routage, comme la carte d'un AS
        /// sur ipinfo : amonts à gauche, ce réseau au centre, avals à droite.
        /// Les amonts d'un amont (les principaux seulement) sont écrits sous lui.
        ///
        /// Rien tant que RIPE Stat n'a pas répondu : la résolution part en
        /// arrière-plan à la première ouverture, l'arbre apparaît à la suivante.
        /// </summary>
        private void AjouterSectionAs()
        {
            var a = _d.As;

            if (a == null)
            {
                AjouterEntete("Réseau (AS)", "\uE909");
                Contenu.Children.Add(new TextBlock
                {
                    Text = _asDelaiDepasse
                        ? "Non déterminé — RIPE Stat n'a pas répondu."
                        : "Résolution en cours…",
                    FontSize = 12,
                    Foreground = Ressource("TexteSecondaire", Brushes.Gray)
                });
                return;
            }

            AjouterEntete("Réseau (AS)", "\uE909");

            // Le dessin : des boîtes reliées par des courbes, comme la carte de
            // connexité d'ipinfo — amonts des amonts en haut, avals en bas.
            var arbre = new ArbreAs { Margin = new Thickness(0, 2, 0, 4) };
            arbre.Definir(a);
            Contenu.Children.Add(arbre);

            var legende = new StringBuilder();
            if (!string.IsNullOrWhiteSpace(a.Prefixe)) legende.Append("Préfixe " + a.Prefixe + " · ");
            legende.Append(a.NombreAmonts + " amonts · " + a.NombreAvals + " avals · " + a.NombrePairs + " pairs");

            Contenu.Children.Add(new TextBlock
            {
                Text = legende.ToString(),
                FontSize = 10.5,
                Foreground = Ressource("TexteSecondaire", Brushes.Gray),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 6)
            });
        }

        private Brush Ressource(string cle, Brush defaut)
            => TryFindResource(cle) as Brush ?? defaut;

        private static string Date(DateTime? quand)
            => quand.HasValue ? quand.Value.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss") : "";

        /// <summary>
        /// La fiche en PDF : le service la compose (même contenu que la popup,
        /// plus la liste complète des amonts et des avals sous le graphique),
        /// puis l'interface l'ouvre dans le lecteur PDF par défaut — comme la modale
        /// web l'ouvre dans un onglet. C'est le lecteur qui propose l'enregistrement.
        /// </summary>
        private async void SurExporter(object sender, RoutedEventArgs e)
        {
            try
            {
                string? base64 = await NetMonitorIpcClient.ExportFicheIpAsync(_d.Ip);
                if (string.IsNullOrEmpty(base64))
                {
                    Boite.Show(this,
                        LanguageManager.Get("Erreur lors de la génération du PDF.") ?? "Erreur lors de la génération du PDF.",
                        "NetMonitor", MessageBoxButton.OK, MessageBoxImage.Error);
                    return;
                }

                byte[] pdf = Convert.FromBase64String(base64);

                string dossier = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "MCEMonitor", "Fiches");
                System.IO.Directory.CreateDirectory(dossier);

                string fichier = System.IO.Path.Combine(dossier,
                    $"NetMonitor_Fiche_{_d.Ip}_{DateTime.Now:yyyyMMdd_HHmmss}.pdf");
                System.IO.File.WriteAllBytes(fichier, pdf);

                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = fichier,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                Boite.Show(this, (LanguageManager.Get("Erreur :") ?? "Erreur :") + " " + ex.Message,
                    "NetMonitor", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void SurFermer(object sender, RoutedEventArgs e) => Close();

        private void EnTete_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed)
            {
                try { DragMove(); }
                catch (InvalidOperationException) { }
            }
        }
    }
}
