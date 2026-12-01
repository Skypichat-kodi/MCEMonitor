using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MCEMonitor.Languages;

namespace NetMonitor.UI
{
    /// <summary>
    /// Fenêtre d'édition des adresses des listes officielles.
    ///
    /// Une seule adresse pour Microsoft et pour Amazon, trois pour Google — d'où une
    /// liste de champs construite à l'exécution plutôt qu'un formulaire figé.
    /// </summary>
    public partial class FenetreUrlListe : Window
    {
        private readonly List<TextBox> _champs = new();
        private readonly List<string> _libelles = new();

        /// <summary>Adresses saisies, dans l'ordre des libellés fournis.</summary>
        public List<string> Valeurs { get; private set; } = new();

        public FenetreUrlListe(string titre, List<(string Libelle, string Valeur)> champs)
        {
            InitializeComponent();

            TexteTitre.Text = titre;

            foreach (var (libelle, valeur) in champs)
            {
                var bloc = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };

                bloc.Children.Add(new TextBlock
                {
                    Text = libelle,
                    FontSize = 11,
                    Margin = new Thickness(0, 0, 0, 4),
                    Foreground = (TryFindResource("TexteSecondaire") as Brush) ?? Brushes.Gray
                });

                var champ = new TextBox
                {
                    Text = valeur,
                    Style = TryFindResource("ChampParametre") as Style,
                    VerticalContentAlignment = VerticalAlignment.Center
                };

                _champs.Add(champ);
                _libelles.Add(libelle);
                bloc.Children.Add(champ);

                ZoneChamps.Children.Add(bloc);
            }
        }

        private void EnTete_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            try { DragMove(); } catch { }
        }

        private void SurAnnuler(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }

        private void SurValider(object sender, RoutedEventArgs e)
        {
            TexteErreur.Text = "";

            var valeurs = new List<string>();

            for (int i = 0; i < _champs.Count; i++)
            {
                string valeur = _champs[i].Text.Trim();

                // Microsoft peut rester vide : l'adresse est alors découverte depuis la
                // page de téléchargement, son fichier portant la date du jour.
                if (valeur.Length == 0 && !_libelles[i].Contains("Microsoft", StringComparison.OrdinalIgnoreCase))
                {
                    TexteErreur.Text = string.Format(
                        LanguageManager.Get("Adresse vide pour : {0}") ?? "Adresse vide pour : {0}", _libelles[i]);
                    return;
                }

                if (valeur.Length > 0 &&
                    !valeur.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                    !valeur.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    TexteErreur.Text = LanguageManager.Get("L’adresse doit commencer par http:// ou https://")
                                       ?? "L'adresse doit commencer par http:// ou https://";
                    return;
                }

                valeurs.Add(valeur);
            }

            Valeurs = valeurs;
            DialogResult = true;
            Close();
        }
    }
}
