using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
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
        private readonly IpDetailsDto _d;
        private readonly string _resume;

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

            Globe.CentrerSur(d.CodePays, d.Pays, PlusGrave(_d.SeveriteBloquee, _d.DerniereSeverite));

            AppliquerFond();
            AppliquerOrigine();

            Construire();
            _resume = Resume();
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
                ("Sens",          _d.DerniereVue.HasValue || _d.EstBloquee ? (_d.EstSortant ? "Sortant" : "Entrant") : null),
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
            var listes = new List<(string, string?)>();

            if (_d.Listes != null)
                foreach (var l in _d.Listes)
                    listes.Add((l.Nom, l.Presente ? "✔ oui" : "✗ non"));

            listes.Add(("Scanner connu", _d.EstScannerConnu ? "✔ oui" : "✗ non"));
            listes.Add(("Marquée Safe manuellement", _d.SafeManuel ? "✔ oui" : "✗ non"));

            AjouterSection("Listes et confiance", "\uE8FD", listes.ToArray());
        }

        private void AjouterSection(string titre, string icone, (string libelle, string? valeur)[] lignes)
        {
            var retenues = lignes.Where(l => !string.IsNullOrWhiteSpace(l.valeur)).ToList();
            if (retenues.Count == 0) return;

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
                    Foreground = Ressource("Texte", Brushes.White),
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

        private Brush Ressource(string cle, Brush defaut)
            => TryFindResource(cle) as Brush ?? defaut;

        private static string Date(DateTime? quand)
            => quand.HasValue ? quand.Value.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss") : "";

        // ─── Copie de la fiche ───

        private string Resume()
        {
            var sb = new StringBuilder();
            sb.AppendLine($"IP : {_d.Ip}");

            if (_d.EstBloquee)
            {
                sb.AppendLine($"Bloquée le : {Date(_d.BloqueeLe)} par {_d.BloquePar} ({_d.SeveriteBloquee})");
                if (!string.IsNullOrWhiteSpace(_d.RaisonBlocage)) sb.AppendLine($"Raison : {_d.RaisonBlocage}");
            }

            if (_d.NombreAlertes > 0)
                sb.AppendLine($"Alertes : {_d.NombreAlertes} (première {Date(_d.PremiereVue)}, dernière {Date(_d.DerniereVue)})");

            if (_d.Tentatives > 0)
                sb.AppendLine($"Tentatives sur l'IP bloquée : {_d.Tentatives}");

            if (!string.IsNullOrWhiteSpace(_d.Fai) || !string.IsNullOrWhiteSpace(_d.Organisation))
                sb.AppendLine($"FAI : {_d.Fai} — {_d.Organisation}");

            if (!string.IsNullOrWhiteSpace(_d.Pays))
                sb.AppendLine($"Pays : {_d.Pays} {_d.Ville}");

            return sb.ToString().TrimEnd();
        }

        private void SurCopier(object sender, RoutedEventArgs e)
        {
            try
            {
                Clipboard.SetText(_resume);
            }
            catch
            {
                // Presse-papiers occupé par un autre programme : sans gravité.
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
