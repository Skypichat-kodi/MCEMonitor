using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using MCEMonitor.Languages;
using MCEMonitor.UI.Partage;

namespace MCEMonitor.UI
{
    /// <summary>
    /// Fenêtre de téléchargement, avec progression.
    ///
    /// Elle sert à lego et Caddy — qu'elle installe — comme à la mise à jour de
    /// MCEMonitor, qui ne fait que télécharger : dans ce cas le bouton final annonce
    /// « Installer » et l'installateur prend le relais une fois la fenêtre fermée.
    /// </summary>
    public partial class FenetreTelechargement : Window
    {
        private readonly CancellationTokenSource _annulation = new();
        private readonly Func<IProgress<double>, CancellationToken, Task> _installation;
        private readonly string _texteTermine;
        private readonly string _libelleBouton;
        private readonly string _texteEnCours;

        /// <summary>Vrai si l'installation s'est déroulée jusqu'au bout.</summary>
        public bool Reussi { get; private set; }

        /// <summary>
        /// Vrai quand l'utilisateur a cliqué sur le bouton final (« Fermer » ou
        /// « Installer »). Faux s'il a fermé la fenêtre autrement : la mise à jour,
        /// elle, ne relance l'installateur que sur un clic explicite.
        /// </summary>
        public bool BoutonFinalClique { get; private set; }

        public FenetreTelechargement()
            : this(LanguageManager.Get("Téléchargement de lego") ?? "Téléchargement de lego",
                   TelechargeurLego.InstallerAsync)
        { }

        /// <summary>
        /// Fenêtre générique : un titre, et l'installation à mener. Elle sert à lego
        /// comme à Caddy, qui sont téléchargés au même moment et de la même façon.
        ///
        /// Les paramètres facultatifs servent à la mise à jour : un texte d'explication
        /// propre, la phrase affichée à la fin, et le libellé du bouton final.
        /// </summary>
        public FenetreTelechargement(string titre,
                                     Func<IProgress<double>, CancellationToken, Task> installation,
                                     string? explication = null,
                                     string? texteTermine = null,
                                     string? libelleBouton = null,
                                     string? texteEnCours = null)
        {
            InitializeComponent();

            _installation = installation;
            TexteTitre.Text = titre;

            _texteTermine  = texteTermine
                ?? (LanguageManager.Get("Installation terminée.") ?? "Installation terminée.");
            _libelleBouton = libelleBouton
                ?? (LanguageManager.Get("Fermer") ?? "Fermer");

            // Fin de barre : « Installation… » pour lego et Caddy, « Téléchargement… »
            // pour une mise à jour — qui ne fait que télécharger, à ce stade.
            _texteEnCours = texteEnCours
                ?? (LanguageManager.Get("Installation…") ?? "Installation…");

            if (explication != null)
                TexteExplication.Text = explication;

            BoutonFermer.Content = _libelleBouton;

            // Le travail démarre dès que la fenêtre est visible : l'utilisateur
            // n'a rien d'autre à faire que regarder, ou annuler.
            Loaded += async (_, _) => await ExecuterAsync();
            Closed += (_, _) => _annulation.Cancel();
        }

        private async Task ExecuterAsync()
        {
            var progression = new Progress<double>(fraction =>
            {
                BarreProgression.Value = fraction;

                TexteEtat.Text = fraction >= 0.85 && fraction < 1
                    ? _texteEnCours
                    : $"{fraction * 100:F0} %";
            });

            try
            {
                await _installation(progression, _annulation.Token);

                Reussi = true;
                BarreProgression.Value = 1.0;
                TexteEtat.Text = _texteTermine;
                BoutonAnnuler.Visibility = Visibility.Collapsed;
                BoutonFermer.Content   = _libelleBouton;
                BoutonFermer.Visibility = Visibility.Visible;
            }
            catch (OperationCanceledException)
            {
                TexteEtat.Text = LanguageManager.Get("Téléchargement annulé.") ?? "Téléchargement annulé.";
                BoutonAnnuler.Visibility = Visibility.Collapsed;
                BoutonFermer.Visibility = Visibility.Visible;
            }
            catch (Exception ex)
            {
                TexteEtat.Text = (LanguageManager.Get("Échec :") ?? "Échec :") + " " + ex.Message;
                BoutonAnnuler.Visibility = Visibility.Collapsed;
                BoutonFermer.Visibility = Visibility.Visible;

                CoreLog.Error("HTTPS", "Téléchargement de lego : " + ex.Message);
            }
        }

        private void EnTete_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed)
            {
                try { DragMove(); }
                catch (InvalidOperationException) { }
            }
        }

        private void SurAnnuler(object sender, RoutedEventArgs e)
        {
            _annulation.Cancel();
            Close();
        }

        private void SurFermer(object sender, RoutedEventArgs e)
        {
            if (Reussi) BoutonFinalClique = true;
            Close();
        }
    }
}
