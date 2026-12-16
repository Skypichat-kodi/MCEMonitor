using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Reflection;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using MailKit.Net.Smtp;
using MailKit.Security;
using MCEMonitor.Languages;
using MCEMonitor.Utils;
using MimeKit;

namespace MCEMonitor.UI
{
    public partial class FenetrePrincipale : Window
    {
        /// <summary>
        /// Autres machines du réseau, telles que déclarées dans la fenêtre dédiée.
        /// Conservées en mémoire parce que l'enregistrement reconstruit la configuration
        /// de zéro : sans ce champ, la liste serait perdue à chaque enregistrement.
        /// </summary>
        private List<Partage.ServeurSupplementaire> _serveursSupplementaires = new();

        /// <summary>
        /// Sous-domaines des quatre modules de cette machine. Ils ne se saisissent plus :
        /// le nom est fixe, seul le domaine décide de l adresse complète, et les autres
        /// machines reçoivent le leur par la fenêtre des autres serveurs.
        /// </summary>
        private string _sousNet    = "netmonitor";
        private string _sousRom    = "rommonitor";
        private string _sousSystem = "systemmonitor";
        private string _sousMedia  = "mediamonitor";

        /// <summary>
        /// Interroge l'état de la passerelle tant que l'onglet HTTPS est affiché.
        /// Sans lui, l'état n'était lu qu'au démarrage de MCEMonitor : une passerelle
        /// démarrée entre-temps — par la tâche planifiée, par une autre fenêtre, ou à
        /// la main — laissait le bouton « Démarrer » actif devant un service qui
        /// tournait déjà.
        /// </summary>
        private System.Windows.Threading.DispatcherTimer? _minuteurPasserelle;

        private bool _rafraichissementPasserelle;

        // « --force-update » : la vérification au démarrage retente la dernière
        // version publiée même si c'est celle qui est déjà installée.
        private readonly bool _forcerMaj;

        public FenetrePrincipale(bool forcerMaj = false)
        {
            _forcerMaj = forcerMaj;

            InitializeComponent();

            // Journal : tous les clics sur des boutons et tous les changements
            // d'onglet ou de liste sont tracés, sans instrumenter chaque handler.
            AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(JournaliserClic), true);
            AddHandler(Selector.SelectionChangedEvent, new RoutedEventHandler(JournaliserSelection), true);

            ChargerConfigEmail();
            ChargerConfigHttps();
            ChargerAbout();
            CaseMajAuto.IsChecked = GestionnaireMaj.ReceptionAuto();
            ChargerMedia();
            ChargerRom();
            ChargerSystem();
            ChargerWake();
            ChargerStop();
            ChargerOnOff();
            ChargerNet();

            // Les modules restent masqués tant que l'envoi d'emails n'est pas
            // opérationnel, comme dans la version WinForms.
            VerrouillerOngletsModules();

            // Bandeau d'avertissement si la machine tourne sur batterie.
            ChargerAlimentation();

            // Les tâches planifiées peuvent être créées ou supprimées ailleurs
            // (autre session, planificateur Windows) : on relit leur état.
            ChargerMinuteurTaches();

            // Photo des taches planifiees a l ouverture, ecrite dans le journal.
            _ = RafraichirToutesLesTachesAsync(journaliser: true);

            // Les interfaces des modules réécrivent leurs fichiers de configuration :
            // on recharge les champs quand cela arrive.
            ChargerSurveillanceConfigs();

            // L'état du serveur est vérifié une fois la fenêtre affichée, pour ne
            // pas retarder son ouverture par un contrôle réseau.
            Loaded += async (s, e) =>
            {
                // La zone de licence doit s'ouvrir sur son début, pas sur sa fin.
                CadreLicence.ScrollToTop();

                await VerifierSmtpAuDemarrageAsync();

                // Une seule requête par lancement, et seulement si la case est cochée.
                // Avec --force-update, on la fait même case décochée : c'est le test.
                if (_forcerMaj)
                    await VerifierMajAsync(silencieux: true, forcer: true);
                else if (GestionnaireMaj.ReceptionAuto())
                    await VerifierMajAsync(silencieux: true);
            };
        }

        // ============================================================
        //  Déplacement de la fenêtre par l'en-tête, la barre de titre
        //  du système étant désactivée (WindowStyle=None)
        // ============================================================
        // ============================================================
        //  Journalisation des événements de l'interface
        // ============================================================
        private void JournaliserClic(object sender, RoutedEventArgs e)
        {
            DependencyObject? source = e.OriginalSource as DependencyObject;

            while (source is not null and not ButtonBase)
                source = ParentDe(source);

            if (source is not ButtonBase bouton)
                return;

            CoreLog.Info("UI", "Clic : " + NomDuBouton(bouton));
        }

        private void JournaliserSelection(object sender, RoutedEventArgs e)
        {
            if (e.OriginalSource is TabControl onglets)
            {
                // Le Header est le plus souvent une chaine traduite (loc:Tr) ; il peut
                // aussi etre un panneau (icone + libelle), d ou les deux lectures.
                string titre = "?";

                if (onglets.SelectedItem is TabItem item)
                {
                    titre = item.Header as string
                            ?? TexteDe(item.Header as DependencyObject)
                            ?? "?";
                }

                CoreLog.Info("UI", "Onglet : " + titre);

                // L'état de la passerelle peut changer sans nous. Tant que l'onglet
                // est affiché, on l'interroge toutes les cinq secondes ; ailleurs, la
                // veille s'arrête.
                if (onglets.SelectedItem == OngletHttps)
                    DemarrerVeillePasserelle();
                else
                    ArreterVeillePasserelle();

                // Un message d'enregistrement décrit une action ponctuelle : il ne
                // suit pas d'un module à l'autre.
                EffacerMessages();

                // Le journal du test SMTP ne concerne que l'onglet Email : il disparaît
                // dès qu'on le quitte, et revient au prochain test.
                if (onglets.SelectedItem is TabItem selectionne && selectionne != OngletEmail)
                    CadreJournal.Visibility = Visibility.Collapsed;
            }
            else if (e.OriginalSource is ComboBox liste)
            {
                string valeur = (liste.SelectedItem as ComboBoxItem)?.Content?.ToString()
                                 ?? liste.Text ?? string.Empty;

                // Les selections vides correspondent a l initialisation des listes :
                // elles n apportent rien au journal.
                if (string.IsNullOrWhiteSpace(valeur))
                    return;

                string nom = string.IsNullOrWhiteSpace(liste.Name) ? "(liste)" : liste.Name;
                CoreLog.Info("UI", $"Liste {nom} : {valeur}");
            }
        }

        private static DependencyObject? ParentDe(DependencyObject objet)
            => objet is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(objet)
                : LogicalTreeHelper.GetParent(objet);

        private static string NomDuBouton(ButtonBase bouton)
        {
            // 1. le nom XAML, quand il existe : c'est le plus precis
            if (!string.IsNullOrWhiteSpace(bouton.Name))
                return bouton.Name;

            // 2. l'infobulle : par exemple « Fermer » pour le bouton ✕
            if (bouton.ToolTip is string infobulle && !string.IsNullOrWhiteSpace(infobulle))
                return infobulle.Trim();

            // 3. le libelle porte directement par le bouton
            if (bouton.Content is string texte && !string.IsNullOrWhiteSpace(texte))
                return texte.Trim();

            // 4. le libelle dessine dans son contenu (icone + texte)
            string? trouve = TexteDe(bouton.Content as DependencyObject);
            return string.IsNullOrWhiteSpace(trouve) ? "(bouton)" : trouve;
        }

        private static string? TexteDe(DependencyObject? racine)
        {
            if (racine is null)
                return null;

            if (racine is TextBlock bloc && !string.IsNullOrWhiteSpace(bloc.Text))
                return bloc.Text;

            if (racine is Visual or System.Windows.Media.Media3D.Visual3D)
            {
                int enfants = VisualTreeHelper.GetChildrenCount(racine);

                for (int i = 0; i < enfants; i++)
                {
                    string? texte = TexteDe(VisualTreeHelper.GetChild(racine, i));

                    if (!string.IsNullOrWhiteSpace(texte))
                        return texte;
                }
            }

            // En-tetes et contenus pas encore realises visuellement : arbre logique.
            foreach (object enfant in LogicalTreeHelper.GetChildren(racine))
            {
                if (enfant is DependencyObject objet)
                {
                    string? texte = TexteDe(objet);

                    if (!string.IsNullOrWhiteSpace(texte))
                        return texte;
                }
            }

            return null;
        }

        private void EnTete_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed)
            {
                try
                {
                    DragMove();
                }
                catch (InvalidOperationException)
                {
                    // Le bouton’a été relâché avant le début du glisser
                }
            }
        }

        private void SurReduire(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState.Minimized;
        }

        private void SurFermer(object sender, RoutedEventArgs e)
        {
            Close();
        }

        // ============================================================
        //  Rafraîchissement périodique de l'état des tâches planifiées
        // ============================================================

        private readonly DispatcherTimer _minuteurTaches = new() { Interval = TimeSpan.FromSeconds(30) };

        private void ChargerMinuteurTaches()
        {
            _minuteurTaches.Tick += async (s, e) => await RafraichirToutesLesTachesAsync();
            _minuteurTaches.Start();
        }

        private async Task RafraichirToutesLesTachesAsync(bool journaliser = false)
        {
            try
            {
                // Les interrogations passent par schtasks : hors du thread d'interface,
                // sinon la fenêtre se figerait à chaque cycle.
                var etats = await Task.Run(() => new[]
                {
                    TaskSchedulerHelper.MediaMonitorServiceTaskExists(),
                    TaskSchedulerHelper.RomMonitorTaskExists(),
                    TaskSchedulerHelper.SystemMonitorTaskExists(),
                    TaskSchedulerHelper.NetMonitorTaskExists(),
                    TaskSchedulerHelper.WakeTaskExists(),
                    TaskSchedulerHelper.StopTaskExists(),
                    TaskSchedulerHelper.ShutdownTaskExists()
                });

                _tacheMediaExiste  = etats[0];
                _tacheRomExiste    = etats[1];
                _tacheSystemExiste = etats[2];
                _tacheNetExiste    = etats[3];
                _tacheWakeExiste   = etats[4];
                _tacheStopExiste   = etats[5];
                _tacheArretExiste  = etats[6];

                MetAJourBoutonAutomatique();
                MetAJourBoutonAutomatiqueRom();
                MetAJourBoutonAutomatiqueSystem();
                MetAJourBoutonAutomatiqueNet();
                MetAJourBoutonAutomatiqueWake();
                MetAJourBoutonAutomatiqueStop();
                MetAJourBoutonAutomatiqueArret();

                // Au demarrage seulement : le minuteur de 30 s ne doit pas noyer le
                // journal, mais on veut savoir ce qui etait actif a l ouverture.
                if (journaliser)
                    JournaliserEtatTaches();
            }
            catch
            {
                // État inconnu : les boutons conservent leur libellé précédent.
            }
        }

        // ============================================================
        //  Surveillance des fichiers de configuration des modules
        // ============================================================

        private readonly DispatcherTimer _minuteurConfigs = new() { Interval = TimeSpan.FromSeconds(3) };

        private (DateTime ecriture, long taille) _etatConfigRom;
        private (DateTime ecriture, long taille) _etatConfigSystem;
        private (DateTime ecriture, long taille) _etatConfigNet;

        private static (DateTime, long) Empreinte(string chemin)
        {
            try
            {
                if (!File.Exists(chemin))
                    return (DateTime.MinValue, 0);

                var info = new FileInfo(chemin);
                return (info.LastWriteTimeUtc, info.Length);
            }
            catch
            {
                return (DateTime.MinValue, 0);
            }
        }

        private void ChargerSurveillanceConfigs()
        {
            _etatConfigRom    = Empreinte(FichierConfigRom);
            _etatConfigSystem = Empreinte(FichierConfigSystem);
            _etatConfigNet    = Empreinte(FichierConfigNet);

            _minuteurConfigs.Tick += (s, e) => VerifierConfigsModifiees();
            _minuteurConfigs.Start();
        }

        private void VerifierConfigsModifiees()
        {
            var rom = Empreinte(FichierConfigRom);
            if (rom != _etatConfigRom) { _etatConfigRom = rom; ChargerReglagesRom(); }

            var system = Empreinte(FichierConfigSystem);
            if (system != _etatConfigSystem) { _etatConfigSystem = system; ChargerReglagesSystem(); }

            var net = Empreinte(FichierConfigNet);
            if (net != _etatConfigNet) { _etatConfigNet = net; ChargerReglagesNet(); }
        }

        // ============================================================
        //  Alimentation : bandeau d'avertissement sur batterie
        // ============================================================

        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS statut);

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct SYSTEM_POWER_STATUS
        {
            public byte ACLineStatus;      // 0 = sur batterie, 1 = sur secteur, 255 = inconnu
            public byte BatteryFlag;
            public byte BatteryLifePercent;
            public byte SystemStatusFlag;
            public int  BatteryLifeTime;
            public int  BatteryFullLifeTime;
        }

        private void ChargerAlimentation()
        {
            MetAJourBandeauBatterie();

            // WM_POWERBROADCAST arrive immédiatement au changement de source
            // d'alimentation : bien plus réactif qu'un contrôle périodique.
            SourceInitialized += (s, e) =>
            {
                if (PresentationSource.FromVisual(this) is System.Windows.Interop.HwndSource source)
                    source.AddHook(MessageAlimentation);
            };
        }

        private const int WM_POWERBROADCAST        = 0x0218;
        private const int PBT_APMPOWERSTATUSCHANGE = 0x000A;

        private IntPtr MessageAlimentation(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool traite)
        {
            if (message == WM_POWERBROADCAST && wParam.ToInt32() == PBT_APMPOWERSTATUSCHANGE)
                MetAJourBandeauBatterie();

            return IntPtr.Zero;
        }

        private void MetAJourBandeauBatterie()
        {
            bool surBatterie = false;

            try
            {
                if (GetSystemPowerStatus(out var statut))
                    surBatterie = statut.ACLineStatus == 0;
            }
            catch
            {
                // Pas d'information d'alimentation : on n'affiche rien.
            }

            BandeauBatterie.Visibility = surBatterie ? Visibility.Visible : Visibility.Collapsed;
        }

        // ============================================================
        //  ONGLET EMAIL
        // ============================================================

        private void ChargerConfigEmail()
        {
            var cfg = EmailConfig.Load();

            ChampSmtpServer.Text       = cfg.Server;
            ChampSmtpPort.Text         = cfg.Port.ToString();
            ChampExpediteur.Text       = cfg.From;
            ChampMotDePasse.Password   = cfg.Password;
            ChampDestinataire.Text     = cfg.To;

            foreach (var item in ChoixSecurite.Items)
            {
                if (item is System.Windows.Controls.ComboBoxItem choix &&
                    string.Equals(choix.Content?.ToString(), cfg.SecurityMode,
                                  StringComparison.OrdinalIgnoreCase))
                {
                    ChoixSecurite.SelectedItem = choix;
                    break;
                }
            }

            if (ChoixSecurite.SelectedItem == null && ChoixSecurite.Items.Count > 0)
                ChoixSecurite.SelectedIndex = 0;
        }

        // Le mot de passe est saisi soit masqué, soit en clair : les deux contrôles
        // coexistent et l'on ne lit que celui qui est visible.
        private string MotDePasseSaisi =>
            ChampMotDePasseVisible.Visibility == Visibility.Visible
                ? ChampMotDePasseVisible.Text
                : ChampMotDePasse.Password;

        private void SurAfficherMotDePasse(object sender, RoutedEventArgs e)
        {
            if (ChampMotDePasse.Visibility == Visibility.Visible)
            {
                ChampMotDePasseVisible.Text = ChampMotDePasse.Password;

                ChampMotDePasse.Visibility        = Visibility.Collapsed;
                ChampMotDePasseVisible.Visibility = Visibility.Visible;

                BoutonAfficher.Content = LanguageManager.Get("Masquer") ?? "Masquer";
            }
            else
            {
                ChampMotDePasse.Password = ChampMotDePasseVisible.Text;

                ChampMotDePasseVisible.Visibility = Visibility.Collapsed;
                ChampMotDePasse.Visibility        = Visibility.Visible;

                BoutonAfficher.Content = LanguageManager.Get("Afficher") ?? "Afficher";
            }
        }

        private async void SurEnregistrerEmail(object sender, RoutedEventArgs e)
        {
            var cfg = new EmailConfig
            {
                Server       = ChampSmtpServer.Text.Trim(),
                Port         = int.TryParse(ChampSmtpPort.Text, out int port) ? port : 465,
                From         = ChampExpediteur.Text.Trim(),
                Password     = MotDePasseSaisi.Trim(),
                To           = ChampDestinataire.Text.Trim(),
                SecurityMode = ModeSecuriteChoisi()
            };

            cfg.Save();

            CoreLog.Info("Mail", $"Configuration enregistrée : {cfg.Server}:{cfg.Port}, "
                               + $"{cfg.SecurityMode}, expéditeur {cfg.From}");

            Confirmer(LanguageManager.Get("Configuration Email enregistrée")
                      ?? "Configuration Email enregistrée");

            // Le contrôle repart du fichier qui vient d'être écrit : cache vidé (0).
            // Les modules suivent le résultat : si le serveur ne répond plus, ils
            // se masquent ; s'il répond, ils reviennent.
            BoutonEnregistrer.IsEnabled = false;

            try
            {
                var statut = await SmtpHealthChecker.CheckAsync(0);
                AppliquerStatutSmtp(statut);
                AppliquerVerrouillageSelonStatut(statut);
            }
            finally
            {
                BoutonEnregistrer.IsEnabled = true;
            }
        }

        private string ModeSecuriteChoisi()
        {
            if (ChoixSecurite.SelectedItem is System.Windows.Controls.ComboBoxItem choix)
                return choix.Content?.ToString() ?? "SSL";

            return "SSL";
        }

        private async void SurTesterEmail(object sender, RoutedEventArgs e)
        {
            // Comme dans la version WinForms, le test porte sur la configuration
            // enregistrée : les modifications non enregistrées ne sont pas prises
            // en compte.
            var cfg = EmailConfig.Load();

            CadreJournal.Visibility = Visibility.Visible;
            ZoneJournal.Clear();
            BoutonTester.IsEnabled = false;
            TexteConfirmation.Visibility = Visibility.Collapsed;

            CoreLog.Info("Mail", "Test SMTP demandé");

            Journaliser(LanguageManager.Get("Démarrage du test SMTP…") ?? "Démarrage du test SMTP…");

            try
            {
                Journaliser(
                    (LanguageManager.Get("Résolution DNS du serveur") ?? "Résolution DNS du serveur") +
                    $" {cfg.Server}…");

                var addresses = await Dns.GetHostAddressesAsync(cfg.Server);
                if (addresses.Length > 0)
                    Journaliser($"IP : {addresses[0]}");

                Journaliser(
                    (LanguageManager.Get("Connexion au serveur SMTP sur le port")
                     ?? "Connexion au serveur SMTP sur le port") +
                    $" {cfg.Port}…");

                var options = cfg.SecurityMode.ToUpperInvariant() switch
                {
                    "SSL"      => SecureSocketOptions.SslOnConnect,
                    "TLS"      => SecureSocketOptions.StartTls,
                    "STARTTLS" => SecureSocketOptions.StartTls,
                    "NONE"     => SecureSocketOptions.None,
                    _          => SecureSocketOptions.Auto
                };

                using var client = new SmtpClient();

                await client.ConnectAsync(cfg.Server, cfg.Port, options);
                Journaliser($"Connexion établie ({options})");

                Journaliser(LanguageManager.Get("Authentification…") ?? "Authentification…");
                await client.AuthenticateAsync(cfg.From, cfg.Password);
                Journaliser(LanguageManager.Get("Authentification réussie.")
                            ?? "Authentification réussie.");

                Journaliser(LanguageManager.Get("Envoi du message de test…")
                            ?? "Envoi du message de test…");

                var message = new MimeMessage();
                message.From.Add(new MailboxAddress("MCEMonitor", cfg.From));
                message.To.Add(new MailboxAddress(cfg.To, cfg.To));
                message.Subject = "Test SMTP MCEMonitor";
                message.Body    = new TextPart("plain") { Text = "Ceci est un test SMTP." };

                await client.SendAsync(message);
                Journaliser(LanguageManager.Get("Email envoyé avec succès !")
                            ?? "Email envoyé avec succès !");

                await client.DisconnectAsync(true);
                Journaliser(LanguageManager.Get("Déconnexion du serveur.")
                            ?? "Déconnexion du serveur.");

                SmtpHealthChecker.MarkAsReady();
                AppliquerStatutSmtp(SmtpStatus.Ready);
                DeverrouillerOngletsModules();

                Confirmer(LanguageManager.Get("Email envoyé avec succès !")
                          ?? "Email envoyé avec succès !");

                CoreLog.Info("Mail", "Test SMTP réussi");
            }
            catch (Exception ex)
            {
                CoreLog.Warn("Mail", "Test SMTP échoué : " + ex.Message);

                Journaliser((LanguageManager.Get("ERREUR : ") ?? "ERREUR : ") + ex.Message);
                await RafraichirStatutSmtpAsync(0);
            }
            finally
            {
                BoutonTester.IsEnabled = true;
            }
        }

        private void Journaliser(string ligne)
        {
            ZoneJournal.AppendText($"[{DateTime.Now:HH:mm:ss}] {ligne}{Environment.NewLine}");
            ZoneJournal.ScrollToEnd();
        }

        private void Confirmer(string message)
        {
            TexteConfirmation.Text       = "✔ " + message;
            TexteConfirmation.Visibility = Visibility.Visible;
        }

        // ============================================================
        //  État du serveur SMTP
        // ============================================================

        // ============================================================
        //  Verrouillage des modules tant que l'email n'est pas opérationnel
        // ============================================================

        private System.Windows.Controls.TabItem[] OngletsModules => new[]
        {
            OngletMedia, OngletRom, OngletSystem, OngletNet, OngletWake, OngletStop
        };

        private void VerrouillerOngletsModules()
        {
            foreach (var onglet in OngletsModules)
                onglet.Visibility = Visibility.Collapsed;

            CoreLog.Info("Mail", "Onglets modules verrouillés (SMTP indisponible)");
        }

        private void DeverrouillerOngletsModules()
        {
            foreach (var onglet in OngletsModules)
                onglet.Visibility = Visibility.Visible;

            CoreLog.Info("Mail", "Onglets modules débloqués (SMTP opérationnel)");
        }

        // Un module masqué ne peut pas rester sélectionné : on retombe sur l'onglet Email.
        private void AppliquerVerrouillageSelonStatut(SmtpStatus statut)
        {
            if (statut == SmtpStatus.Ready)
            {
                DeverrouillerOngletsModules();
                return;
            }

            if (OngletsModules.Any(o => o.IsSelected))
                OngletEmail.IsSelected = true;

            VerrouillerOngletsModules();
        }

        private async Task VerifierSmtpAuDemarrageAsync()
        {
            // Contrôle sans cache : au démarrage, on veut l'état réel.
            var statut = await SmtpHealthChecker.CheckAsync(0);
            AppliquerStatutSmtp(statut);

            CoreLog.Info("Mail", $"Contrôle SMTP au démarrage : {statut}");

            if (statut == SmtpStatus.Ready)
            {
                DeverrouillerOngletsModules();
                return;
            }

            Boite.Show(this,
                LanguageManager.Get("Ui.SmtpRequired") ?? "L'envoi d'Email est impossible. Vous devez obligatoirement entrer un SMTP valide pour pouvoir profiter de l'ensemble de MCEMonitor.",
                LanguageManager.Get("Configuration Email requise") ?? "Configuration Email requise",
                MessageBoxButton.OK,
                MessageBoxImage.Information);

            OngletEmail.IsSelected = true;
        }

        private async Task RafraichirStatutSmtpAsync(int cacheMinutes = 10)
        {
            var status = await SmtpHealthChecker.CheckAsync(cacheMinutes);
            AppliquerStatutSmtp(status);

            CoreLog.Info("Mail", $"Contrôle SMTP : {status}");
        }

        private void AppliquerStatutSmtp(SmtpStatus status)
        {
            Color couleur = status switch
            {
                SmtpStatus.Ready                            => Color.FromRgb(76, 175, 80),
                SmtpStatus.NotConfigured                    => Color.FromRgb(160, 160, 160),
                SmtpStatus.Unreachable or SmtpStatus.AuthFailed => Color.FromRgb(220, 60, 60),
                _                                           => Color.FromRgb(230, 150, 30)
            };

            PastilleStatut.Fill = new SolidColorBrush(couleur);

            TexteStatut.Text = status switch
            {
                SmtpStatus.Ready         => LanguageManager.Get("Connexion SMTP opérationnelle.")
                                            ?? "Connexion SMTP opérationnelle.",
                SmtpStatus.NotConfigured => LanguageManager.Get("Configuration email incomplète.")
                                            ?? "Configuration email incomplète.",
                SmtpStatus.Unreachable   => LanguageManager.Get("Le serveur SMTP ne répond pas.")
                                            ?? "Le serveur SMTP ne répond pas.",
                SmtpStatus.AuthFailed    => LanguageManager.Get("Identifiants SMTP refusés.")
                                            ?? "Identifiants SMTP refusés.",
                _                        => LanguageManager.Get("Statut SMTP inconnu.")
                                            ?? "Statut SMTP inconnu."
            };
        }

        // ============================================================
        //  ONGLET MEDIAMONITOR
        // ============================================================

        private readonly DispatcherTimer _minuteurService  = new() { Interval = TimeSpan.FromSeconds(3) };
        private readonly DispatcherTimer _minuteurRapports = new() { Interval = TimeSpan.FromSeconds(10) };

        // Empêche le minuteur de rabattre l'interrupteur pendant une action.
        private bool _basculeEnCours;
        private bool _tacheMediaExiste;

        private static string CheminServiceMedia => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "MCEMonitor",
            "MediaMonitor.Service.exe");

        private static bool ServiceMediaEnCours =>
            Process.GetProcessesByName("MediaMonitor.Service").Length > 0;

        private static bool InterfaceMediaOuverte =>
            Process.GetProcessesByName("MediaMonitor.UI").Length > 0;

        private void ChargerMedia()
        {
            MetAJourEtatService();
            MetAJourLibellesRapports();
            MetAJourBoutonAutomatique();

            // Sans élévation, Windows refuse de lire l'état d'une tâche planifiée
            // créée en SYSTEM : le bouton resterait rouge sans explication.
            if (!EstEleve())
            {
                AfficherMessage(
                    "Fenêtre non élevée : Windows refusera la création et la lecture des tâches planifiées. " +
                    "Ce message ne doit pas apparaître dans la version livrée, qui exige l'élévation.",
                    alerte: true);
            }

            _minuteurService.Tick  += (s, e) => MetAJourEtatService();
            _minuteurRapports.Tick += (s, e) => MetAJourLibellesRapports();
            _minuteurService.Start();
            _minuteurRapports.Start();

            // La détection de la tâche planifiée passe par schtasks : hors du thread
            // d'interface, pour ne pas figer la fenêtre à l'ouverture.
            _ = RafraichirTacheMediaAsync();
        }

        private static bool EstEleve()
        {
            try
            {
                using var identite = WindowsIdentity.GetCurrent();
                return new WindowsPrincipal(identite).IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch
            {
                return false;
            }
        }

        private async Task RafraichirTacheMediaAsync()
        {
            try
            {
                _tacheMediaExiste = await Task.Run(TaskSchedulerHelper.MediaMonitorServiceTaskExists);
                MetAJourBoutonAutomatique();
            }
            catch
            {
                // État inconnu : le bouton conserve son libellé précédent.
            }
        }

        /// <summary>
        /// Écrit dans le journal l'état des sept tâches planifiées tel qu'il vient
        /// d'être relevé : on sait ainsi ce qui était actif à l'ouverture.
        /// </summary>
        private void JournaliserEtatTaches()
        {
            var releve = new (string Tache, bool Active)[]
            {
                ("MCEMonitor_MediaMonitorService",  _tacheMediaExiste),
                ("MCEMonitor_RomMonitorService",    _tacheRomExiste),
                ("MCEMonitor_SystemMonitorService", _tacheSystemExiste),
                ("MCEMonitor_NetMonitorService",    _tacheNetExiste),
                ("MCEMonitor_WakeMonitor",          _tacheWakeExiste),
                ("MCEMonitor_StopMonitor",          _tacheStopExiste),
                ("MCEMonitor_Shutdown",             _tacheArretExiste)
            };

            int actives = 0;

            foreach ((string tache, bool active) in releve)
            {
                if (active)
                    actives++;

                CoreLog.Info("Tâches", $"{tache} : {(active ? "active" : "inactive")}");
            }

            CoreLog.Info("Tâches", $"État au démarrage : {actives}/{releve.Length} active(s)");
        }

        private void MetAJourBoutonAutomatique()
        {
            BoutonAutomatique.Content = _tacheMediaExiste
                ? (LanguageManager.Get("Automatique ON")  ?? "Automatique ON")
                : (LanguageManager.Get("Automatique OFF") ?? "Automatique OFF");

            // Vert quand la tâche existe, rouge sinon : même code couleur que WinForms.
            BoutonAutomatique.Style = (Style)FindResource(
                _tacheMediaExiste ? "BoutonSucces" : "BoutonDanger");
        }

        private void MetAJourEtatService()
        {
            if (_basculeEnCours)
                return;

            bool actif = ServiceMediaEnCours;

            BasculeService.IsChecked = actif;

            TexteEtatService.Text = actif
                ? (LanguageManager.Get("Service MediaMonitor : actif")  ?? "Service MediaMonitor : actif")
                : (LanguageManager.Get("Service MediaMonitor : arrêté") ?? "Service MediaMonitor : arrêté");
        }

        private async void SurBasculeService(object sender, RoutedEventArgs e)
        {
            if (_basculeEnCours)
                return;

            _basculeEnCours = true;

            CoreLog.Info("MediaMonitor", "Service : "
                                + (ServiceMediaEnCours ? "arrêt demandé" : "démarrage demandé"));

            try
            {
                if (ServiceMediaEnCours)
                {
                    if (InterfaceMediaOuverte)
                    {
                        BasculeService.IsChecked = true;
                        AfficherMessage(
                            LanguageManager.Get("Impossible d'arrêter MediaMonitor.Service tant que MediaMonitor.UI est ouvert. Veuillez fermer MediaMonitor.UI d'abord.")
                            ?? "Impossible d'arrêter MediaMonitor.Service tant que MediaMonitor.UI est ouvert. Veuillez fermer MediaMonitor.UI d'abord.",
                            alerte: true);
                        return;
                    }

                    foreach (var processus in Process.GetProcessesByName("MediaMonitor.Service"))
                        processus.Kill();
                }
                else
                {
                    if (!await DemarrerServiceMediaAsync())
                        return;

                    DemarrerTrayMedia();
                }
            }
            catch (Exception ex)
            {
                AfficherMessage((LanguageManager.Get("Erreur : ") ?? "Erreur : ") + ex.Message, alerte: true);
            }
            finally
            {
                _basculeEnCours = false;
            }

            await Task.Delay(700);
            MetAJourEtatService();

            CoreLog.Info("MediaMonitor", "Service : "
                                + (ServiceMediaEnCours ? "en cours" : "arrêté"));
        }

        /// <summary>
        /// Arrête le service noyau WinDivert, que la capture de NetMonitor laisse chargé
        /// même après la fermeture de son handle.
        ///
        /// Le pilote de capture fait refuser le démarrage de certains jeux protégés par
        /// un anti-cheat — Ricochet, pour Call of Duty, voit un pilote de capture actif
        /// et bloque le lancement. Arrêter NetMonitor ne suffit donc pas.
        /// </summary>
        private static async Task DechargerPiloteWinDivertAsync()
        {
            try
            {
                var psi = new ProcessStartInfo("sc.exe", "stop WinDivert")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };

                using var processus = Process.Start(psi);

                if (processus != null)
                    await processus.WaitForExitAsync();
            }
            catch
            {
                // Pilote absent ou déjà arrêté : l'arrêt du service, lui, a bien eu lieu.
            }
        }

        private async Task<bool> DemarrerServiceMediaAsync()
        {
            if (!File.Exists(CheminServiceMedia))
            {
                BasculeService.IsChecked = false;
                AfficherMessage(LanguageManager.Get("MediaMonitor.Service.exe introuvable.")
                                ?? "MediaMonitor.Service.exe introuvable.", alerte: true);
                return false;
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = CheminServiceMedia,
                UseShellExecute = true
            });

            // Le service a besoin d'un court instant pour apparaître dans la liste
            // des processus : on lui laisse le temps avant de conclure à un échec.
            await Task.Delay(1200);

            if (!ServiceMediaEnCours)
            {
                BasculeService.IsChecked = false;
                AfficherMessage("Le service MediaMonitor.Service n'a pas pu démarrer.", alerte: true);
                return false;
            }

            return true;
        }

        private static void DemarrerTrayMedia()
        {
            string cheminTray = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "MCEMonitor",
                "MediaMonitor.Tray.exe");

            if (!File.Exists(cheminTray))
            {
                cheminTray = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                    "MCEMonitor",
                    "MediaMonitor.Tray.exe");
            }

            if (File.Exists(cheminTray))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = cheminTray,
                    UseShellExecute = true
                });
            }
        }

        private async void SurAutomatisationMedia(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_tacheMediaExiste)
                {
                    var reponse = Boite.Show(this, 
                        LanguageManager.Get("Voulez-vous vraiment désactiver l'automatisation MediaMonitor ?")
                        ?? "Voulez-vous vraiment désactiver l'automatisation MediaMonitor ?",
                        LanguageManager.Get("Confirmation") ?? "Confirmation",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Warning);

                    if (reponse != MessageBoxResult.Yes)
                        return;

                    string resultat = await Task.Run(TaskSchedulerHelper.DeleteMediaMonitorServiceTask);
                    JournaliserTache("MediaMonitor", "MCEMonitor_MediaMonitorService", "suppression", resultat);
                    AfficherMessage(resultat);
                }
                else
                {
                    string resultat = await Task.Run(TaskSchedulerHelper.CreateMediaMonitorServiceTask);
                    JournaliserTache("MediaMonitor", "MCEMonitor_MediaMonitorService", "création", resultat);
                    AfficherMessage(resultat);
                }

                await RafraichirTacheMediaAsync();
            }
            catch (Exception ex)
            {
                AfficherMessage((LanguageManager.Get("Erreur : ") ?? "Erreur : ") + ex.Message, alerte: true);
            }
        }

        private async void SurOuvrirMediaUI(object sender, RoutedEventArgs e)
        {
            if (!ServiceMediaEnCours)
            {
                var reponse = Boite.Show(this, 
                    (LanguageManager.Get("Le service MediaMonitor n'est pas en cours d'exécution.")
                     ?? "Le service MediaMonitor n'est pas en cours d'exécution.")
                    + "\n\n" +
                    (LanguageManager.Get("Voulez-vous le démarrer maintenant ?")
                     ?? "Voulez-vous le démarrer maintenant ?"),
                    LanguageManager.Get("Service non démarré") ?? "Service non démarré",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);

                if (reponse != MessageBoxResult.Yes)
                    return;

                if (!await DemarrerServiceMediaAsync())
                    return;

                MetAJourEtatService();

                // Parité WinForms : le Tray démarre avec le service.
                DemarrerTrayMedia();
            }

            try
            {
                string cheminUI = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "MediaMonitor.UI.exe");

                if (!File.Exists(cheminUI))
                {
                    AfficherMessage("MediaMonitor.UI.exe est introuvable dans le dossier de MCEMonitor.", alerte: true);
                    return;
                }

                string langue = LanguageManager.CurrentLanguage ?? "fr-FR";

                Process.Start(new ProcessStartInfo
                {
                    FileName = cheminUI,
                    Arguments = $"--from-mcem -lang {langue}",
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                AfficherMessage("Erreur lors de l'ouverture de MediaMonitor.UI : " + ex.Message, alerte: true);
            }
        }

        // ============================================================
        //  Rapports planifiés de MediaMonitor
        // ============================================================

        private static string FichierPlanification => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "MCEMonitor",
            "Logs",
            "MediaMonitor.Schedule.log");

        private void MetAJourLibellesRapports()
        {
            AppliquerLibelleRapport(texteProchain: LireDernierStatut("[CODE01]"), champ: TexteProchainRapport);
            AppliquerLibelleRapport(texteProchain: LireDernierStatut("[CODE02]"), champ: TexteDernierRapport);
        }

        // Une ligne sans contenu est masquée : sinon elle réserve une bande vide
        // entre l'état du service et les boutons.
        private static void AppliquerLibelleRapport(string texteProchain, System.Windows.Controls.TextBlock champ)
        {
            if (string.IsNullOrWhiteSpace(texteProchain))
            {
                champ.Text = string.Empty;
                champ.Visibility = Visibility.Collapsed;
                return;
            }

            champ.Text = texteProchain;
            champ.Visibility = Visibility.Visible;
        }

        private static string LireDernierStatut(string marqueur)
        {
            try
            {
                if (!File.Exists(FichierPlanification))
                    return string.Empty;

                string? ligne = File.ReadLines(FichierPlanification)
                    .Reverse()
                    .FirstOrDefault(l => l.Contains(marqueur));

                if (string.IsNullOrWhiteSpace(ligne))
                    return string.Empty;

                int idx = ligne.IndexOf("] ");
                if (idx > 0)
                    ligne = ligne.Substring(idx + 2);

                return TraduireCodeStatut(ligne);
            }
            catch
            {
                return string.Empty;
            }
        }

        // Les lignes du journal portent un code machine du genre [CODE01]|12:30|2h ;
        // on les rend lisibles, dans la langue de l'interface.
        private static string TraduireCodeStatut(string ligne)
        {
            if (string.IsNullOrWhiteSpace(ligne))
                return string.Empty;

            if (ligne.StartsWith("[CODE01]|"))
            {
                var parties = ligne.Substring("[CODE01]|".Length).Split('|');
                string heure = parties.Length > 0 ? parties[0] : "";
                string dans  = parties.Length > 1 ? parties[1] : "";

                string libelle = LanguageManager.Get("Prochain envoi du rapport prévu à")
                                 ?? "Prochain envoi du rapport prévu à";
                string libelleDans = LanguageManager.Get("dans") ?? "dans";

                return $"{libelle} {heure} ({libelleDans} {dans})";
            }

            if (ligne.StartsWith("[CODE02]|"))
            {
                string valeur = ligne.Substring("[CODE02]|".Length).Trim();

                if (valeur == "AUCUN")
                    return LanguageManager.Get("Aucun rapport envoyé") ?? "Aucun rapport envoyé";

                return (LanguageManager.Get("Rapport envoyé à") ?? "Rapport envoyé à") + " " + valeur;
            }

            return ligne;
        }

        /// <summary>
        /// Trace une creation ou une suppression de tache planifiee, avec le retour
        /// de schtasks. Les retours multiples (StopMonitor) sont aplatis sur une ligne.
        /// </summary>
        private static void JournaliserTache(
            string domaine, string nomTache, string action, string resultat)
        {
            string detail = resultat.Replace('\r', ' ')
                                    .Replace('\n', ' ')
                                    .Trim();

            string message = $"Tâche {nomTache} : {action} -> {detail}";

            if (resultat.Contains("ERREUR", StringComparison.OrdinalIgnoreCase))
                CoreLog.Warn(domaine, message);
            else
                CoreLog.Info(domaine, message);
        }

        // ------------------------------------------------------------
        //  Messages d'action
        //
        //  Les sept zones de message des onglets partagent le même sort :
        //  elles s'effacent d'elles-mêmes après quelques secondes, et à chaque
        //  changement d'onglet. Une confirmation « service rechargé » n'a pas à
        //  rester à l'écran une heure.
        // ------------------------------------------------------------
        private readonly Dictionary<TextBlock, DispatcherTimer> _minuteursMessage = new();

        private void AfficherMessageZone(TextBlock zone, string message, bool alerte)
        {
            zone.Text = message;
            zone.Foreground = (Brush)FindResource(alerte ? "Erreur" : "TexteSecondaire");
            zone.Visibility = Visibility.Visible;

            if (_minuteursMessage.TryGetValue(zone, out var ancien))
                ancien.Stop();

            // Une erreur mérite d'être lue ; une confirmation peut partir vite.
            var minuteur = new DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(alerte ? 15 : 6)
            };

            minuteur.Tick += (_, _) =>
            {
                minuteur.Stop();
                _minuteursMessage.Remove(zone);
                zone.Visibility = Visibility.Collapsed;
            };

            _minuteursMessage[zone] = minuteur;
            minuteur.Start();
        }

        private void MasquerMessage(TextBlock zone)
        {
            if (_minuteursMessage.TryGetValue(zone, out var minuteur))
            {
                minuteur.Stop();
                _minuteursMessage.Remove(zone);
            }

            zone.Visibility = Visibility.Collapsed;
        }

        private void EffacerMessages()
        {
            foreach (var zone in new[]
                     {
                         MessageOnOff, MessageMedia, MessageRom, MessageSystem,
                         MessageNet, MessageWake, MessageStop
                     })
            {
                MasquerMessage(zone);
            }
        }

        private void AfficherMessage(string message, bool alerte = false)
        {
            AfficherMessageZone(MessageMedia, message, alerte);
        }

        // ============================================================
        //  ONGLET ROMMONITOR
        // ============================================================

        private readonly DispatcherTimer _minuteurServiceRom = new() { Interval = TimeSpan.FromSeconds(3) };

        private bool _basculeRomEnCours;
        private bool _tacheRomExiste;

        private static string CheminServiceRom => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "MCEMonitor",
            "RomMonitor.Service.exe");

        private static string FichierConfigRom => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "MCEMonitor",
            "RomMonitor.config");

        private static bool ServiceRomEnCours =>
            Process.GetProcessesByName("RomMonitor.Service").Length > 0;

        private static bool InterfaceRomOuverte =>
            Process.GetProcessesByName("RomMonitor.UI").Length > 0;

        private void ChargerRom()
        {
            MetAJourEtatServiceRom();
            MetAJourBoutonAutomatiqueRom();
            ChargerReglagesRom();

            if (!EstEleve())
            {
                MessageRom.Text = (LanguageManager.Get("Ui.NotElevatedService") ?? "Fenêtre non élevée : la gestion du service et des tâches planifiées sera refusée par Windows.");
                MessageRom.Foreground = (Brush)FindResource("Erreur");
                MessageRom.Visibility = Visibility.Visible;
            }

            _minuteurServiceRom.Tick += (s, e) => MetAJourEtatServiceRom();
            _minuteurServiceRom.Start();

            _ = RafraichirTacheRomAsync();
        }

        private void MetAJourEtatServiceRom()
        {
            if (_basculeRomEnCours)
                return;

            bool actif = ServiceRomEnCours;

            BasculeServiceRom.IsChecked = actif;

            TexteEtatServiceRom.Text = actif
                ? (LanguageManager.Get("Service RomMonitor : actif")  ?? "Service RomMonitor : actif")
                : (LanguageManager.Get("Service RomMonitor : arrêté") ?? "Service RomMonitor : arrêté");
        }

        private async Task RafraichirTacheRomAsync()
        {
            try
            {
                _tacheRomExiste = await Task.Run(TaskSchedulerHelper.RomMonitorTaskExists);
                MetAJourBoutonAutomatiqueRom();
            }
            catch { }
        }

        private void MetAJourBoutonAutomatiqueRom()
        {
            BoutonAutomatiqueRom.Content = _tacheRomExiste
                ? (LanguageManager.Get("Automatique ON")  ?? "Automatique ON")
                : (LanguageManager.Get("Automatique OFF") ?? "Automatique OFF");

            BoutonAutomatiqueRom.Style = (Style)FindResource(
                _tacheRomExiste ? "BoutonSucces" : "BoutonDanger");
        }

        private async void SurBasculeServiceRom(object sender, RoutedEventArgs e)
        {
            if (_basculeRomEnCours)
                return;

            _basculeRomEnCours = true;

            // Le message d'enregistrement décrit l'état du service au moment du clic :
            // il devient faux dès qu'on le démarre ou qu'on l'arrête.
            MasquerMessage(MessageRom);

            CoreLog.Info("RomMonitor", "Service : "
                                + (ServiceRomEnCours ? "arrêt demandé" : "démarrage demandé"));

            try
            {
                if (ServiceRomEnCours)
                {
                    if (InterfaceRomOuverte)
                    {
                        BasculeServiceRom.IsChecked = true;
                        MessageRom.Text = "Impossible d'arrêter RomMonitor.Service tant que RomMonitor.UI est ouvert.";
                        MessageRom.Foreground = (Brush)FindResource("Erreur");
                        MessageRom.Visibility = Visibility.Visible;
                        return;
                    }

                    foreach (var processus in Process.GetProcessesByName("RomMonitor.Service"))
                        processus.Kill();
                }
                else
                {
                    if (!File.Exists(CheminServiceRom))
                    {
                        BasculeServiceRom.IsChecked = false;
                        MessageRom.Text = "RomMonitor.Service.exe introuvable.";
                        MessageRom.Foreground = (Brush)FindResource("Erreur");
                        MessageRom.Visibility = Visibility.Visible;
                        return;
                    }

                    Process.Start(new ProcessStartInfo
                    {
                        FileName = CheminServiceRom,
                        UseShellExecute = true
                    });

                    await Task.Delay(1200);

                    if (!ServiceRomEnCours)
                    {
                        BasculeServiceRom.IsChecked = false;
                        MessageRom.Text = "Le service RomMonitor.Service n'a pas pu démarrer.";
                        MessageRom.Foreground = (Brush)FindResource("Erreur");
                        MessageRom.Visibility = Visibility.Visible;
                        return;
                    }

                    DemarrerTray("RomMonitor.Tray.exe");
                }
            }
            catch (Exception ex)
            {
                MessageRom.Text = "Erreur : " + ex.Message;
                MessageRom.Foreground = (Brush)FindResource("Erreur");
                MessageRom.Visibility = Visibility.Visible;
            }
            finally
            {
                _basculeRomEnCours = false;
            }

            await Task.Delay(700);
            MetAJourEtatServiceRom();

            CoreLog.Info("RomMonitor", "Service : "
                                + (ServiceRomEnCours ? "en cours" : "arrêté"));
        }

        // Lance le Tray associé au service, dans Program Files ou Program Files (x86).
        private static void DemarrerTray(string nomTray)
        {
            try
            {
                // Comme dans l'ancienne interface : ne pas relancer un Tray qui tourne déjà.
                string nomProcessus = Path.GetFileNameWithoutExtension(nomTray);

                if (Process.GetProcessesByName(nomProcessus).Length > 0)
                    return;

                foreach (var racine in new[]
                         {
                             Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                             Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
                         })
                {
                    string chemin = Path.Combine(racine, "MCEMonitor", nomTray);

                    if (File.Exists(chemin))
                    {
                        Process.Start(new ProcessStartInfo { FileName = chemin, UseShellExecute = true });
                        return;
                    }
                }
            }
            catch { }
        }

        private async void SurAutomatisationRom(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_tacheRomExiste)
                {
                    var reponse = Boite.Show(this, 
                        LanguageManager.Get("Voulez-vous vraiment désactiver l'automatisation RomMonitor ?")
                        ?? "Voulez-vous vraiment désactiver l'automatisation RomMonitor ?",
                        LanguageManager.Get("Confirmation") ?? "Confirmation",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Warning);

                    if (reponse != MessageBoxResult.Yes)
                        return;

                    string resultat = await Task.Run(TaskSchedulerHelper.DeleteRomMonitorTask);
                    // Parité WinForms : la tâche du Tray suit celle du service.
                    await Task.Run(TaskSchedulerHelper.DeleteRomTrayTask);
                    JournaliserTache("RomMonitor", "MCEMonitor_RomMonitorService", "suppression", resultat);
                    AfficherMessageRom(resultat);
                }
                else
                {
                    string resultat = await Task.Run(TaskSchedulerHelper.CreateRomMonitorTask);
                    // Parité WinForms : la tâche du Tray suit celle du service.
                    if (!TaskSchedulerHelper.RomTrayTaskExists())
                        await Task.Run(TaskSchedulerHelper.CreateRomTrayTask);
                    JournaliserTache("RomMonitor", "MCEMonitor_RomMonitorService", "création", resultat);
                    AfficherMessageRom(resultat);
                }

                await RafraichirTacheRomAsync();
            }
            catch (Exception ex)
            {
                AfficherMessageRom("Erreur : " + ex.Message);
            }
        }

        private void AfficherMessageRom(string message)
        {
            AfficherMessageZone(MessageRom, message,
                message.StartsWith("ERREUR", StringComparison.OrdinalIgnoreCase));
        }

        private async void SurOuvrirRomUI(object sender, RoutedEventArgs e)
        {
            if (!ServiceRomEnCours)
            {
                var reponse = Boite.Show(this, 
                    (LanguageManager.Get("Le service RomMonitor n'est pas en cours d'exécution.")
                     ?? "Le service RomMonitor n'est pas en cours d'exécution.")
                    + "\n\n" +
                    (LanguageManager.Get("Voulez-vous le démarrer maintenant ?")
                     ?? "Voulez-vous le démarrer maintenant ?"),
                    LanguageManager.Get("Service non démarré") ?? "Service non démarré",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);

                if (reponse != MessageBoxResult.Yes)
                    return;

                if (!File.Exists(CheminServiceRom))
                {
                    AfficherMessageRom("RomMonitor.Service.exe introuvable.");
                    return;
                }

                Process.Start(new ProcessStartInfo { FileName = CheminServiceRom, UseShellExecute = true });

                await Task.Delay(1200);
                MetAJourEtatServiceRom();

                // Parité WinForms : le Tray démarre avec le service.
                DemarrerTray("RomMonitor.Tray.exe");
            }

            try
            {
                string cheminUI = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "RomMonitor.UI.exe");

                if (!File.Exists(cheminUI))
                {
                    AfficherMessageRom("RomMonitor.UI.exe est introuvable dans le dossier de MCEMonitor.");
                    return;
                }

                Process.Start(new ProcessStartInfo
                {
                    FileName  = cheminUI,
                    Arguments = $"--from-mcem -lang {LanguageManager.CurrentLanguage ?? "fr-FR"}",
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                AfficherMessageRom("Erreur lors de l'ouverture de RomMonitor.UI : " + ex.Message);
            }
        }

        // ============================================================
        //  Réglages de RomMonitor
        // ============================================================

        private static Dictionary<string, string> LireConfigRom()
        {
            var valeurs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            if (!File.Exists(FichierConfigRom))
                return valeurs;

            foreach (string ligne in File.ReadAllLines(FichierConfigRom))
            {
                if (string.IsNullOrWhiteSpace(ligne) || ligne.StartsWith("#", StringComparison.Ordinal))
                    continue;

                var parties = ligne.Split('=', 2);
                if (parties.Length != 2)
                    continue;

                valeurs[parties[0].Trim()] = parties[1].Trim();
            }

            return valeurs;
        }

        private void ChargerReglagesRom()
        {
            var config = LireConfigRom();

            ChampRomIntervalle.Text    = config.TryGetValue("Interval", out var intervalle) && int.TryParse(intervalle, out int i) ? i.ToString() : "60";
            ChampRomSeuilDanger.Text   = config.TryGetValue("DiskSpaceWarnPercent", out var danger) && int.TryParse(danger, out int d) ? d.ToString() : "10";
            ChampRomSeuilCritique.Text = config.TryGetValue("DiskSpaceCriticalPercent", out var critique) && int.TryParse(critique, out int c) ? c.ToString() : "5";
            ChampRomDelai.Text         = config.TryGetValue("AlertCooldownHours", out var delai) && int.TryParse(delai, out int h) ? h.ToString() : "24";

            CaseRomSmart.IsChecked = !config.TryGetValue("AlertOnSmartFailure", out var smart)
                                     || !smart.Equals("false", StringComparison.OrdinalIgnoreCase);

            ChampRomIoSeuil.Text      = config.TryGetValue("DiskIoWarnPercent", out var ioSeuil) && int.TryParse(ioSeuil, out int s1) ? s1.ToString() : "200";
            ChampRomIoCritique.Text   = config.TryGetValue("DiskIoCriticalPercent", out var ioCrit) && int.TryParse(ioCrit, out int s2) ? s2.ToString() : "400";
            ChampRomIoReleves.Text    = config.TryGetValue("DiskIoConfirmTicks", out var ioRel) && int.TryParse(ioRel, out int s3) ? s3.ToString() : "6";
            ChampRomIoIntervalle.Text = config.TryGetValue("DiskIoIntervalSeconds", out var ioMes) && int.TryParse(ioMes, out int s4) ? s4.ToString() : "10";

            CaseRomIo.IsChecked = !config.TryGetValue("AlertOnDiskIo", out var ioAlert)
                                  || !ioAlert.Equals("false", StringComparison.OrdinalIgnoreCase);
        }

        private async void SurEnregistrerReglagesRom(object sender, RoutedEventArgs e)
        {
            try
            {
                // Bornes reprises des contrôles WinForms d'origine
                int intervalle = Borner(ChampRomIntervalle.Text,    15, 1440, 60);
                int danger     = Borner(ChampRomSeuilDanger.Text,    5,  100, 10);
                int critique   = Borner(ChampRomSeuilCritique.Text,  1,  100,  5);
                int delai      = Borner(ChampRomDelai.Text,          1,  168, 24);

                int ioSeuil    = Borner(ChampRomIoSeuil.Text,      100, 1000, 200);
                int ioCritique = Borner(ChampRomIoCritique.Text,   150, 1000, 400);
                int ioReleves  = Borner(ChampRomIoReleves.Text,      1,  60,  6);
                int ioMesure   = Borner(ChampRomIoIntervalle.Text,   5, 300, 10);

                if (ioCritique <= ioSeuil)
                {
                    ioCritique = Math.Min(1000, ioSeuil + 5);
                    ChampRomIoCritique.Text = ioCritique.ToString();
                }

                // Les réglages du serveur web appartiennent à RomMonitor.UI :
                // on les relit pour les réécrire à l'identique.
                var config = LireConfigRom();
                string webEnabled  = config.TryGetValue("WebEnabled",  out var we) ? we : "true";
                string webPort     = config.TryGetValue("WebPort",     out var wp) ? wp : "8085";
                string webUser     = config.TryGetValue("WebUsername", out var wu) ? wu : "admin";
                string webPassword = config.TryGetValue("WebPassword", out var wm) ? wm : "changeme";

                // Seuils en Go : réglés uniquement dans RomMonitor.config
                string warnGo = config.TryGetValue("DiskSpaceWarnGo",     out var wg) ? wg : "10";
                string critGo = config.TryGetValue("DiskSpaceCriticalGo", out var cg) ? cg : "5";

                Directory.CreateDirectory(Path.GetDirectoryName(FichierConfigRom)!);

                var lignes = new[]
                {
                    "# ============================================================",
                    "# RomMonitor.config",
                    "# Configuration du service RomMonitor",
                    "# ============================================================",
                    "",
                    "# Fréquence de contrôle (minutes)",
                    $"Interval={intervalle}",
                    "",
                    "# Seuil d'alerte espace disque (% libre)",
                    $"DiskSpaceWarnPercent={danger}",
                    $"DiskSpaceCriticalPercent={critique}",
                    "",
                    "# Seuil d'alerte espace disque (Go libre)",
                    $"DiskSpaceWarnGo={warnGo}",
                    $"DiskSpaceCriticalGo={critGo}",
                    "",
                    "# Alertes email",
                    $"AlertOnSmartFailure={(CaseRomSmart.IsChecked == true ? "true" : "false")}",
                    "AlertOnLowDiskSpace=true",
                    "",
                    "# Anti-spam : délai minimum entre 2 alertes email du même type (heures)",
                    $"AlertCooldownHours={delai}",
                    "",
                    "# Surcharge disque : alerte si un disque reste occupe au-dela du seuil",
                    $"AlertOnDiskIo={(CaseRomIo.IsChecked == true).ToString().ToLowerInvariant()}",
                    $"DiskIoWarnPercent={ioSeuil}",
                    $"DiskIoCriticalPercent={ioCritique}",
                    $"DiskIoConfirmTicks={ioReleves}",
                    $"DiskIoIntervalSeconds={ioMesure}",
                    "",
                    "# Serveur Web",
                    $"WebEnabled={webEnabled}",
                    $"WebPort={webPort}",
                    $"WebUsername={webUser}",
                    $"WebPassword={webPassword}"
                };

                File.WriteAllLines(FichierConfigRom, lignes);

                CoreLog.Info("RomMonitor", "Réglages enregistrés");

                bool recharge = await ServiceReload.RechargerAsync(ServiceReload.PipeRom);

                if (recharge)
                {
                    CoreLog.Info("RomMonitor", "Service rechargé à chaud");
                    AfficherMessageRom(LanguageManager.Get("Réglages enregistrés, service rechargé.")
                                       ?? "Réglages enregistrés, service rechargé.");
                }
                else if (!ServiceRomEnCours)
                {
                    CoreLog.Info("RomMonitor", "Service arrêté : réglages appliqués à son démarrage");
                    AfficherMessageRom(LanguageManager.Get("Réglages enregistrés. Le service n'est pas démarré : ils seront appliqués à son démarrage.")
                                       ?? "Réglages enregistrés. Le service n'est pas démarré : ils seront appliqués à son démarrage.");
                }
                else
                {
                    CoreLog.Warn("RomMonitor", "Service non notifié : redémarrage nécessaire");
                    AfficherMessageRom(LanguageManager.Get("Réglages enregistrés, mais le service n'a pas pu être notifié : redémarrez-le.")
                                       ?? "Réglages enregistrés, mais le service n'a pas pu être notifié : redémarrez-le.");
                }
            }
            catch (Exception ex)
            {
                AfficherMessageRom("Erreur lors de l'enregistrement : " + ex.Message);
            }
        }

        private static int Borner(string saisie, int minimum, int maximum, int defaut)
        {
            if (!int.TryParse(saisie, out int valeur))
                return defaut;

            return Math.Max(minimum, Math.Min(maximum, valeur));
        }

        // ============================================================
        //  ONGLET SYSTEMMONITOR
        // ============================================================

        private readonly DispatcherTimer _minuteurServiceSystem = new() { Interval = TimeSpan.FromSeconds(3) };

        private bool _basculeSystemEnCours;
        private bool _tacheSystemExiste;

        private static string CheminServiceSystem => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "MCEMonitor",
            "SystemMonitor.Service.exe");

        private static string FichierConfigSystem => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "MCEMonitor",
            "SystemMonitor.config");

        private static bool ServiceSystemEnCours =>
            Process.GetProcessesByName("SystemMonitor.Service").Length > 0;

        private static bool InterfaceSystemOuverte =>
            Process.GetProcessesByName("SystemMonitor.UI").Length > 0;

        private void ChargerSystem()
        {
            MetAJourEtatServiceSystem();
            MetAJourBoutonAutomatiqueSystem();
            ChargerReglagesSystem();

            if (!EstEleve())
            {
                MessageSystem.Text = (LanguageManager.Get("Ui.NotElevatedService") ?? "Fenêtre non élevée : la gestion du service et des tâches planifiées sera refusée par Windows.");
                MessageSystem.Foreground = (Brush)FindResource("Erreur");
                MessageSystem.Visibility = Visibility.Visible;
            }

            _minuteurServiceSystem.Tick += (s, e) => MetAJourEtatServiceSystem();
            _minuteurServiceSystem.Start();

            _ = RafraichirTacheSystemAsync();
        }

        private void MetAJourEtatServiceSystem()
        {
            if (_basculeSystemEnCours)
                return;

            bool actif = ServiceSystemEnCours;

            BasculeServiceSystem.IsChecked = actif;

            TexteEtatServiceSystem.Text = actif
                ? (LanguageManager.Get("Service SystemMonitor : actif")  ?? "Service SystemMonitor : actif")
                : (LanguageManager.Get("Service SystemMonitor : arrêté") ?? "Service SystemMonitor : arrêté");
        }

        private async Task RafraichirTacheSystemAsync()
        {
            try
            {
                _tacheSystemExiste = await Task.Run(TaskSchedulerHelper.SystemMonitorTaskExists);
                MetAJourBoutonAutomatiqueSystem();
            }
            catch { }
        }

        private void MetAJourBoutonAutomatiqueSystem()
        {
            BoutonAutomatiqueSystem.Content = _tacheSystemExiste
                ? (LanguageManager.Get("Automatique ON")  ?? "Automatique ON")
                : (LanguageManager.Get("Automatique OFF") ?? "Automatique OFF");

            BoutonAutomatiqueSystem.Style = (Style)FindResource(
                _tacheSystemExiste ? "BoutonSucces" : "BoutonDanger");
        }

        private async void SurBasculeServiceSystem(object sender, RoutedEventArgs e)
        {
            if (_basculeSystemEnCours)
                return;

            _basculeSystemEnCours = true;

            MasquerMessage(MessageSystem);

            CoreLog.Info("SystemMonitor", "Service : "
                                + (ServiceSystemEnCours ? "arrêt demandé" : "démarrage demandé"));

            try
            {
                if (ServiceSystemEnCours)
                {
                    if (InterfaceSystemOuverte)
                    {
                        BasculeServiceSystem.IsChecked = true;
                        AfficherMessageSystem("Impossible d'arrêter SystemMonitor.Service tant que SystemMonitor.UI est ouvert.", alerte: true);
                        return;
                    }

                    foreach (var processus in Process.GetProcessesByName("SystemMonitor.Service"))
                        processus.Kill();
                }
                else
                {
                    if (!File.Exists(CheminServiceSystem))
                    {
                        BasculeServiceSystem.IsChecked = false;
                        AfficherMessageSystem("SystemMonitor.Service.exe introuvable.", alerte: true);
                        return;
                    }

                    Process.Start(new ProcessStartInfo { FileName = CheminServiceSystem, UseShellExecute = true });

                    await Task.Delay(1200);

                    if (!ServiceSystemEnCours)
                    {
                        BasculeServiceSystem.IsChecked = false;
                        AfficherMessageSystem("Le service SystemMonitor.Service n'a pas pu démarrer.", alerte: true);
                        return;
                    }

                    DemarrerTray("SystemMonitor.Tray.exe");
                }
            }
            catch (Exception ex)
            {
                AfficherMessageSystem("Erreur : " + ex.Message, alerte: true);
            }
            finally
            {
                _basculeSystemEnCours = false;
            }

            await Task.Delay(700);
            MetAJourEtatServiceSystem();

            CoreLog.Info("SystemMonitor", "Service : "
                                + (ServiceSystemEnCours ? "en cours" : "arrêté"));
        }

        private async void SurAutomatisationSystem(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_tacheSystemExiste)
                {
                    var reponse = Boite.Show(this, 
                        LanguageManager.Get("Voulez-vous vraiment désactiver l'automatisation SystemMonitor ?")
                        ?? "Voulez-vous vraiment désactiver l'automatisation SystemMonitor ?",
                        LanguageManager.Get("Confirmation") ?? "Confirmation",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Warning);

                    if (reponse != MessageBoxResult.Yes)
                        return;

                    string resultat = await Task.Run(TaskSchedulerHelper.DeleteSystemMonitorTask);
                    // Parité WinForms : la tâche du Tray suit celle du service.
                    await Task.Run(TaskSchedulerHelper.DeleteSystemTrayTask);
                    JournaliserTache("SystemMonitor", "MCEMonitor_SystemMonitorService", "suppression", resultat);
                    AfficherMessageSystem(resultat);
                }
                else
                {
                    string resultat = await Task.Run(TaskSchedulerHelper.CreateSystemMonitorTask);
                    // Parité WinForms : la tâche du Tray suit celle du service.
                    if (!TaskSchedulerHelper.SystemTrayTaskExists())
                        await Task.Run(TaskSchedulerHelper.CreateSystemTrayTask);
                    JournaliserTache("SystemMonitor", "MCEMonitor_SystemMonitorService", "création", resultat);
                    AfficherMessageSystem(resultat);
                }

                await RafraichirTacheSystemAsync();
            }
            catch (Exception ex)
            {
                AfficherMessageSystem("Erreur : " + ex.Message, alerte: true);
            }
        }

        private void AfficherMessageSystem(string message, bool alerte = false)
        {
            AfficherMessageZone(MessageSystem, message, alerte);
        }

        private async void SurOuvrirSystemUI(object sender, RoutedEventArgs e)
        {
            if (!ServiceSystemEnCours)
            {
                var reponse = Boite.Show(this, 
                    (LanguageManager.Get("Le service SystemMonitor n'est pas en cours d'exécution.")
                     ?? "Le service SystemMonitor n'est pas en cours d'exécution.")
                    + "\n\n" +
                    (LanguageManager.Get("Voulez-vous le démarrer maintenant ?")
                     ?? "Voulez-vous le démarrer maintenant ?"),
                    LanguageManager.Get("Service non démarré") ?? "Service non démarré",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);

                if (reponse != MessageBoxResult.Yes)
                    return;

                if (!File.Exists(CheminServiceSystem))
                {
                    AfficherMessageSystem("SystemMonitor.Service.exe introuvable.", alerte: true);
                    return;
                }

                Process.Start(new ProcessStartInfo { FileName = CheminServiceSystem, UseShellExecute = true });

                await Task.Delay(1200);
                MetAJourEtatServiceSystem();

                // Parité WinForms : le Tray démarre avec le service.
                DemarrerTray("SystemMonitor.Tray.exe");
            }

            try
            {
                string cheminUI = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "SystemMonitor.UI.exe");

                if (!File.Exists(cheminUI))
                {
                    AfficherMessageSystem("SystemMonitor.UI.exe est introuvable dans le dossier de MCEMonitor.", alerte: true);
                    return;
                }

                Process.Start(new ProcessStartInfo
                {
                    FileName  = cheminUI,
                    Arguments = $"--from-mcem -lang {LanguageManager.CurrentLanguage ?? "fr-FR"}",
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                AfficherMessageSystem("Erreur lors de l'ouverture de SystemMonitor.UI : " + ex.Message, alerte: true);
            }
        }

        // ============================================================
        //  Réglages de SystemMonitor
        // ============================================================

        private static Dictionary<string, string> LireConfigSystem()
        {
            var valeurs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            if (!File.Exists(FichierConfigSystem))
                return valeurs;

            foreach (string ligne in File.ReadAllLines(FichierConfigSystem))
            {
                if (string.IsNullOrWhiteSpace(ligne) || ligne.StartsWith("#", StringComparison.Ordinal))
                    continue;

                var parties = ligne.Split('=', 2);
                if (parties.Length != 2)
                    continue;

                valeurs[parties[0].Trim()] = parties[1].Trim();
            }

            return valeurs;
        }

        private void ChargerReglagesSystem()
        {
            var config = LireConfigSystem();

            ChampSystemIntervalle.Text = Valeur(config, "Interval", "5");
            ChampSystemDelai.Text      = Valeur(config, "CpuCooldownMinutes", "15");
            ChampSystemCpu.Text        = Valeur(config, "CpuThresholdPercent", "85");
            ChampSystemRam.Text        = Valeur(config, "RamThresholdPercent", "85");
            ChampSystemTemp.Text       = Valeur(config, "TempThresholdCelsius", "85");
            ChampSystemGpuTemp.Text    = Valeur(config, "GpuTempThresholdCelsius", "85");

            CaseSystemCpu.IsChecked     = EstVrai(config, "AlertOnHighCpu");
            CaseSystemRam.IsChecked     = EstVrai(config, "AlertOnHighRam");
            CaseSystemTemp.IsChecked    = EstVrai(config, "AlertOnHighTemp");
            CaseSystemGpuTemp.IsChecked = EstVrai(config, "AlertOnHighGpuTemp");
        }

        private static string Valeur(Dictionary<string, string> config, string cle, string defaut)
            => config.TryGetValue(cle, out var valeur) ? valeur : defaut;

        // Une clé absente vaut « activé » : c'est le comportement de la version WinForms,
        // qui laisse la case cochée par défaut.
        private static bool EstVrai(Dictionary<string, string> config, string cle)
            => !config.TryGetValue(cle, out var valeur)
               || !valeur.Equals("false", StringComparison.OrdinalIgnoreCase);

        // Variante pour les clés dont le défaut du service est « faux » : sans elle,
        // une clé absente du fichier afficherait une coche que le service n'applique pas.
        private static bool EstVrai(Dictionary<string, string> config, string cle, bool defaut)
            => config.TryGetValue(cle, out var valeur)
                ? !valeur.Equals("false", StringComparison.OrdinalIgnoreCase)
                : defaut;

        private void SurReglerArret(object sender, RoutedEventArgs e)
        {
            string etiquette = (sender as Button)?.Tag?.ToString() ?? "";
            bool   surHeure  = etiquette.StartsWith("heure", StringComparison.Ordinal);
            int    pas       = etiquette.EndsWith("+1", StringComparison.Ordinal) ? 1 : -1;

            var champ = surHeure ? ChampHeureArret : ChampMinuteArret;
            int borne = surHeure ? 23 : 59;

            if (!int.TryParse((champ.Text ?? "").Trim(), out int valeur))
                valeur = 0;

            valeur += pas;

            // Retour circulaire : au-delà de la borne, on repart de l autre côté.
            if (valeur < 0)     valeur = borne;
            if (valeur > borne) valeur = 0;

            champ.Text = valeur.ToString("00");
        }

        private async void SurEnregistrerReglagesSystem(object sender, RoutedEventArgs e)
        {
            try
            {
                int intervalle = Borner(ChampSystemIntervalle.Text, 1, 60, 5);
                int delai      = Borner(ChampSystemDelai.Text,      1, 1440, 15);
                int cpu        = Borner(ChampSystemCpu.Text,       10, 100, 85);
                int ram        = Borner(ChampSystemRam.Text,       10, 100, 85);
                int temp       = Borner(ChampSystemTemp.Text,      40, 110, 85);
                int gpuTemp    = Borner(ChampSystemGpuTemp.Text,   40, 110, 85);

                var config = LireConfigSystem();

                Directory.CreateDirectory(Path.GetDirectoryName(FichierConfigSystem)!);

                var lignes = new[]
                {
                    "# ============================================================",
                    "# SystemMonitor.config",
                    "# Configuration du service SystemMonitor",
                    "# ============================================================",
                    "",
                    "# Fréquence de rafraîchissement (secondes)",
                    $"Interval={intervalle}",
                    "",
                    "# Alertes CPU",
                    $"AlertOnHighCpu={(CaseSystemCpu.IsChecked == true ? "true" : "false")}",
                    $"CpuThresholdPercent={cpu}",
                    $"CpuCooldownMinutes={delai}",
                    "",
                    "# Alertes RAM",
                    $"AlertOnHighRam={(CaseSystemRam.IsChecked == true ? "true" : "false")}",
                    $"RamThresholdPercent={ram}",
                    "",
                    "# Alertes Température CPU",
                    $"AlertOnHighTemp={(CaseSystemTemp.IsChecked == true ? "true" : "false")}",
                    $"TempThresholdCelsius={temp}",
                    "",
                    "# Alertes Température GPU",
                    $"AlertOnHighGpuTemp={(CaseSystemGpuTemp.IsChecked == true ? "true" : "false")}",
                    $"GpuTempThresholdCelsius={gpuTemp}",
                    "",
                    "# Serveur Web",
                    $"WebEnabled={Valeur(config, "WebEnabled", "true")}",
                    $"WebPort={Valeur(config, "WebPort", "8083")}",
                    $"WebUsername={Valeur(config, "WebUsername", "admin")}",
                    $"WebPassword={Valeur(config, "WebPassword", "changeme")}"
                };

                File.WriteAllLines(FichierConfigSystem, lignes);

                CoreLog.Info("SystemMonitor", "Réglages enregistrés");

                bool recharge = await ServiceReload.RechargerAsync(ServiceReload.PipeSystem);

                if (recharge)
                {
                    CoreLog.Info("SystemMonitor", "Service rechargé à chaud");
                    AfficherMessageSystem(LanguageManager.Get("Réglages enregistrés, service rechargé.")
                                       ?? "Réglages enregistrés, service rechargé.");
                }
                else if (!ServiceSystemEnCours)
                {
                    CoreLog.Info("SystemMonitor", "Service arrêté : réglages appliqués à son démarrage");
                    AfficherMessageSystem(LanguageManager.Get("Réglages enregistrés. Le service n'est pas démarré : ils seront appliqués à son démarrage.")
                                       ?? "Réglages enregistrés. Le service n'est pas démarré : ils seront appliqués à son démarrage.");
                }
                else
                {
                    CoreLog.Warn("SystemMonitor", "Service non notifié : redémarrage nécessaire");
                    AfficherMessageSystem(LanguageManager.Get("Réglages enregistrés, mais le service n'a pas pu être notifié : redémarrez-le.")
                                       ?? "Réglages enregistrés, mais le service n'a pas pu être notifié : redémarrez-le.");
                }
            }
            catch (Exception ex)
            {
                AfficherMessageSystem("Erreur lors de l'enregistrement : " + ex.Message, alerte: true);
            }
        }

        // ============================================================
        //  ONGLET WAKEMONITOR
        // ============================================================

        private bool _tacheWakeExiste;

        private static string FichierConfigWake => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "MCEMonitor",
            "WakeMonitor.config");

        private void ChargerWake()
        {
            MetAJourBoutonAutomatiqueWake();
            ChargerReglagesWake();

            if (!EstEleve())
            {
                MessageWake.Text = (LanguageManager.Get("Ui.NotElevatedTasks") ?? "Fenêtre non élevée : la création et la lecture des tâches planifiées seront refusées par Windows.");
                MessageWake.Foreground = (Brush)FindResource("Erreur");
                MessageWake.Visibility = Visibility.Visible;
            }

            _ = RafraichirTacheWakeAsync();
        }

        private async Task RafraichirTacheWakeAsync()
        {
            try
            {
                _tacheWakeExiste = await Task.Run(TaskSchedulerHelper.WakeTaskExists);
                MetAJourBoutonAutomatiqueWake();
            }
            catch { }
        }

        private void MetAJourBoutonAutomatiqueWake()
        {
            BoutonAutomatiqueWake.Content = _tacheWakeExiste
                ? (LanguageManager.Get("Automatique ON")  ?? "Automatique ON")
                : (LanguageManager.Get("Automatique OFF") ?? "Automatique OFF");

            BoutonAutomatiqueWake.Style = (Style)FindResource(
                _tacheWakeExiste ? "BoutonSucces" : "BoutonDanger");
        }

        private async void SurAutomatisationWake(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_tacheWakeExiste)
                {
                    var reponse = Boite.Show(this, 
                        LanguageManager.Get("Voulez-vous vraiment désactiver l'automatisation WakeMonitor ?")
                        ?? "Voulez-vous vraiment désactiver l'automatisation WakeMonitor ?",
                        LanguageManager.Get("Confirmation") ?? "Confirmation",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Warning);

                    if (reponse != MessageBoxResult.Yes)
                        return;

                    string resultat = await Task.Run(TaskSchedulerHelper.DeleteWakeTask);
                    JournaliserTache("WakeMonitor", "MCEMonitor_WakeMonitor", "suppression", resultat);
                    AfficherMessageWake(resultat);
                }
                else
                {
                    string resultat = await Task.Run(TaskSchedulerHelper.CreateWakeTask);
                    JournaliserTache("WakeMonitor", "MCEMonitor_WakeMonitor", "création", resultat);
                    AfficherMessageWake(resultat);
                }

                await RafraichirTacheWakeAsync();
            }
            catch (Exception ex)
            {
                AfficherMessageWake("Erreur : " + ex.Message, alerte: true);
            }
        }

        private void AfficherMessageWake(string message, bool alerte = false)
        {
            AfficherMessageZone(MessageWake, message, alerte);
        }

        // WakeMonitor.exe ne produit un mail que si le dernier événement système est un vrai
        // réveil : lancé à froid, il sort silencieusement. Un bouton nommé « mail de test »
        // doit toujours envoyer quelque chose, sinon on ne sait jamais s'il a fonctionné.
        // Le rapport réel, lui, continue d'être produit par la tâche planifiée.
        private async void SurMailTestWake(object sender, RoutedEventArgs e)
        {
            BoutonMailTestWake.IsEnabled = false;
            AfficherMessageWake(LanguageManager.Get("Ui.TestSending") ?? "Envoi du mail de test en cours…");

            try
            {
                var cfg = EmailConfig.Load();

                await EmailSender.SendAsync(
                    cfg,
                    LanguageManager.Get("Test SMTP WakeMonitor") ?? "Test SMTP WakeMonitor",
                    "<b>Ceci est un mail de test envoyé par MCEMonitor.</b><br><br>" +
                    "Si vous le recevez, la configuration d'envoi est correcte pour WakeMonitor. " +
                    "Le rapport de réveil réel, lui, est envoyé par la tâche planifiée au prochain réveil.",
                    isHtml: true);

                AfficherMessageWake(LanguageManager.Get("Ui.TestSent") ?? "Mail de test envoyé.");
            }
            catch (Exception ex)
            {
                AfficherMessageWake((LanguageManager.Get("Ui.SendFailed") ?? "Échec de l'envoi : ") + ex.Message, alerte: true);
            }
            finally
            {
                BoutonMailTestWake.IsEnabled = true;
            }
        }

        private void SurGererMacsWake(object sender, RoutedEventArgs e)
        {
            try
            {
                var fenetre = new FenetreMacsWol { Owner = this };
                fenetre.ShowDialog();
            }
            catch (Exception ex)
            {
                AfficherMessageWake("Impossible d'ouvrir la gestion des MAC autorisées : " + ex.Message, alerte: true);
            }
        }

        // ============================================================
        //  Réglages de WakeMonitor
        // ============================================================

        private void ChargerReglagesWake()
        {
            if (!File.Exists(FichierConfigWake))
                return;

            foreach (string ligne in File.ReadAllLines(FichierConfigWake))
            {
                if (!ligne.Contains('='))
                    continue;

                var parties = ligne.Split('=');
                string cle = parties[0].Trim();
                bool valeur = parties.Length > 1 && parties[1].Trim().Equals("true", StringComparison.OrdinalIgnoreCase);

                switch (cle)
                {
                    case "IncludePublicIP": CaseWakeIpPublique.IsChecked = valeur; break;
                    case "IncludeLocalIP":  CaseWakeIpLocale.IsChecked   = valeur; break;
                    case "IncludeMAC":      CaseWakeMac.IsChecked        = valeur; break;
                    case "IncludeUSB":      CaseWakeUsb.IsChecked        = valeur; break;
                    case "IncludeCause":    CaseWakeCause.IsChecked      = valeur; break;
                    case "IncludeDuration": CaseWakeDuree.IsChecked      = valeur; break;
                }
            }
        }

        private void SurEnregistrerWake(object sender, RoutedEventArgs e)
        {
            try
            {
                var lignes = new[]
                {
                    $"IncludePublicIP={(CaseWakeIpPublique.IsChecked == true ? "True" : "False")}",
                    $"IncludeLocalIP={(CaseWakeIpLocale.IsChecked == true ? "True" : "False")}",
                    $"IncludeMAC={(CaseWakeMac.IsChecked == true ? "True" : "False")}",
                    $"IncludeUSB={(CaseWakeUsb.IsChecked == true ? "True" : "False")}",
                    $"IncludeCause={(CaseWakeCause.IsChecked == true ? "True" : "False")}",
                    $"IncludeDuration={(CaseWakeDuree.IsChecked == true ? "True" : "False")}"
                };

                Directory.CreateDirectory(Path.GetDirectoryName(FichierConfigWake)!);
                File.WriteAllLines(FichierConfigWake, lignes);

                CoreLog.Info("WakeMonitor", "Réglages enregistrés");

                AfficherMessageWake(LanguageManager.Get("Configuration WakeMonitor enregistrée")
                                    ?? "Configuration WakeMonitor enregistrée");
            }
            catch (Exception ex)
            {
                AfficherMessageWake("Erreur lors de l'enregistrement : " + ex.Message, alerte: true);
            }
        }

        // ============================================================
        //  ONGLET STOPMONITOR
        // ============================================================

        private bool _tacheStopExiste;

        private void ChargerStop()
        {
            MetAJourBoutonAutomatiqueStop();

            if (!EstEleve())
            {
                AfficherMessageStop((LanguageManager.Get("Ui.NotElevatedTasks") ?? "Fenêtre non élevée : la création et la lecture des tâches planifiées seront refusées par Windows."), alerte: true);
            }

            _ = RafraichirTacheStopAsync();
        }

        private async Task RafraichirTacheStopAsync()
        {
            try
            {
                _tacheStopExiste = await Task.Run(TaskSchedulerHelper.StopTaskExists);
                MetAJourBoutonAutomatiqueStop();
            }
            catch { }
        }

        private void MetAJourBoutonAutomatiqueStop()
        {
            BoutonAutomatiqueStop.Content = _tacheStopExiste
                ? (LanguageManager.Get("Automatique ON")  ?? "Automatique ON")
                : (LanguageManager.Get("Automatique OFF") ?? "Automatique OFF");

            BoutonAutomatiqueStop.Style = (Style)FindResource(
                _tacheStopExiste ? "BoutonSucces" : "BoutonDanger");
        }

        private async void SurAutomatisationStop(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_tacheStopExiste)
                {
                    var reponse = Boite.Show(this, 
                        LanguageManager.Get("Voulez-vous vraiment désactiver l'automatisation StopMonitor ?")
                        ?? "Voulez-vous vraiment désactiver l'automatisation StopMonitor ?",
                        LanguageManager.Get("Confirmation") ?? "Confirmation",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Warning);

                    if (reponse != MessageBoxResult.Yes)
                        return;

                    string resultat = await Task.Run(TaskSchedulerHelper.DeleteStopTask);
                    JournaliserTache("StopMonitor", "MCEMonitor_StopMonitor", "suppression", resultat);
                    AfficherMessageStop(resultat);
                }
                else
                {
                    string resultat = await Task.Run(TaskSchedulerHelper.CreateStopTask);
                    JournaliserTache("StopMonitor", "MCEMonitor_StopMonitor", "création", resultat);
                    AfficherMessageStop(resultat);
                }

                await RafraichirTacheStopAsync();
            }
            catch (Exception ex)
            {
                AfficherMessageStop("Erreur : " + ex.Message, alerte: true);
            }
        }

        private void AfficherMessageStop(string message, bool alerte = false)
        {
            AfficherMessageZone(MessageStop, message, alerte);
        }

        // StopMonitor.exe sans argument n'envoie aucun mail : il n'analyse qu'en mode
        // « shutdown » ou « boot ». On envoie donc ici un vrai test SMTP, comme le fait
        // l'onglet Email, plutôt que de lancer un exécutable qui ne fera rien.
        private async void SurMailTestStop(object sender, RoutedEventArgs e)
        {
            BoutonMailTestStop.IsEnabled = false;
            AfficherMessageStop(LanguageManager.Get("Ui.TestSending") ?? "Envoi du mail de test en cours…");

            try
            {
                var cfg = EmailConfig.Load();

                await EmailSender.SendAsync(
                    cfg,
                    LanguageManager.Get("Test SMTP StopMonitor") ?? "Test SMTP StopMonitor",
                    "<b>Ceci est un mail de test envoyé par MCEMonitor.</b><br><br>" +
                    "Si vous le recevez, la configuration d'envoi est correcte pour StopMonitor.",
                    isHtml: true);

                AfficherMessageStop(LanguageManager.Get("Ui.TestSent") ?? "Mail de test envoyé.");
            }
            catch (Exception ex)
            {
                AfficherMessageStop((LanguageManager.Get("Ui.SendFailed") ?? "Échec de l'envoi : ") + ex.Message, alerte: true);
            }
            finally
            {
                BoutonMailTestStop.IsEnabled = true;
            }
        }

        // ============================================================
        //  ONGLET ON/OFF — arrêt programmé
        // ============================================================

        private const string ModeArret  = "shutdown";
        private const string ModeVeille = "sleep";

        private bool _tacheArretExiste;

        private static string FichierConfigArret => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "MCEMonitor",
            "Shutdown.config");

        private void ChargerOnOff()
        {
            ChargerConfigArret();
            MetAJourBoutonAutomatiqueArret();

            if (!EstEleve())
            {
                AfficherMessageOnOff((LanguageManager.Get("Ui.NotElevatedTasks") ?? "Fenêtre non élevée : la création et la lecture des tâches planifiées seront refusées par Windows."), alerte: true);
            }

            _ = RafraichirTacheArretAsync();
        }

        private async Task RafraichirTacheArretAsync()
        {
            try
            {
                _tacheArretExiste = await Task.Run(TaskSchedulerHelper.ShutdownTaskExists);
                MetAJourBoutonAutomatiqueArret();
            }
            catch { }
        }

        private void MetAJourBoutonAutomatiqueArret()
        {
            BoutonAutomatiqueArret.Content = _tacheArretExiste
                ? (LanguageManager.Get("Automatique ON")  ?? "Automatique ON")
                : (LanguageManager.Get("Automatique OFF") ?? "Automatique OFF");

            BoutonAutomatiqueArret.Style = (Style)FindResource(
                _tacheArretExiste ? "BoutonSucces" : "BoutonDanger");
        }

        private string ModeArretChoisi() =>
            ChoixTypeArret.SelectedIndex == 1 ? ModeVeille : ModeArret;

        // ------------------------------------------------------------
        //  Accès distant (HTTPS)
        // ------------------------------------------------------------

        /// <summary>
        /// Charge les réglages du module HTTPS. Tant que la coche est décochée,
        /// les trois groupes restent grisés : le module enregistre des intentions
        /// sans rien lancer, et les modules continuent d être servis en HTTP.
        /// </summary>
        private void ChargerConfigHttps()
        {
            try
            {
                // DisplayMemberPath est déclaré dans le XAML : le poser ici, après
                // ItemsSource, laissait parfois WPF afficher le ToString() des objets,
                // c est-à-dire l identifiant technique du fournisseur.
                cmbHttpsFournisseur.ItemsSource = Partage.FournisseursDns.Tous;

                var config = Partage.HttpsConfig.Charger();

                chkHttpsActif.IsChecked     = config.Actif;
                chkHttpsDdns.IsChecked      = config.Ddns;
                txtHttpsDomaine.Text        = config.Domaine;
                _sousNet    = ValeurOuDefaut(config.SousNetMonitor,    "netmonitor");
                _sousRom    = ValeurOuDefaut(config.SousRomMonitor,    "rommonitor");
                _sousSystem = ValeurOuDefaut(config.SousSystemMonitor, "systemmonitor");
                _sousMedia  = ValeurOuDefaut(config.SousMediaMonitor,  "mediamonitor");

                AfficherSousDomaines();

                // Le sous-domaine n étant plus saisi, l adresse affichée doit suivre
                // le domaine dès qu on le modifie.
                txtHttpsDomaine.TextChanged += (_, _) => AfficherSousDomaines();

                chkHttpsPublierNetMonitor.IsChecked    = config.PublierNetMonitor;
                chkHttpsPublierRomMonitor.IsChecked    = config.PublierRomMonitor;
                chkHttpsPublierSystemMonitor.IsChecked = config.PublierSystemMonitor;
                chkHttpsPublierMediaMonitor.IsChecked  = config.PublierMediaMonitor;
                txtHttpsCibleNet.Text       = PortDeCible(config.CibleNetMonitor);
                txtHttpsCibleRom.Text       = PortDeCible(config.CibleRomMonitor);
                txtHttpsCibleSystem.Text    = PortDeCible(config.CibleSystemMonitor);
                txtHttpsCibleMedia.Text     = PortDeCible(config.CibleMediaMonitor);
                txtHttpsEmail.Text          = config.Email;
                txtHttpsPort.Text           = config.Port.ToString();

                cmbHttpsFournisseur.SelectedItem = Partage.FournisseursDns.ParId(config.Fournisseur);
                _identifiantsDns = config.Identifiants ?? new Dictionary<string, string>();

                AfficherChampsFournisseur();
                AppliquerGrisageHttps();
                AfficherEtatCertificat();

                _serveursSupplementaires = config.ServeursSupplementaires;
                AfficherNombreServeurs();

                _ = RafraichirEtatPasserelleAsync();   // ne bloque pas l ouverture
            }
            catch (Exception ex)
            {
                CoreLog.Error("HTTPS", $"ChargerConfigHttps : {ex.Message}");
            }
        }

        /// <summary>Identifiants saisis, indexés par variable d'environnement.</summary>
        private Dictionary<string, string> _identifiantsDns = new();

        /// <summary>Zones de saisie du fournisseur courant, pour relire les valeurs.</summary>
        private readonly Dictionary<string, TextBox> _champsDns = new();

        private void CmbHttpsFournisseur_Changed(object sender, SelectionChangedEventArgs e)
            => AfficherChampsFournisseur();

        /// <summary>
        /// Reconstruit les champs selon le fournisseur choisi : un jeton pour
        /// Cloudflare, trois clés pour OVH, deux pour Namecheap. Les valeurs déjà
        /// saisies sont conservées d’un fournisseur à l autre.
        /// </summary>
        private void AfficherChampsFournisseur()
        {
            // Mémoriser ce qui est affiché avant de le remplacer.
            EnregistrerChampsAffiches();

            PanneauChampsDns.Children.Clear();
            _champsDns.Clear();

            if (cmbHttpsFournisseur.SelectedItem is not Partage.FournisseurDns fournisseur)
                return;

            foreach (var champ in fournisseur.Champs)
            {
                var grille = new Grid { Margin = new Thickness(0, 0, 0, 8) };
                grille.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(180) });
                grille.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(320) });
                grille.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                var libelle = new TextBlock
                {
                    Text = LanguageManager.Get(champ.Libelle) ?? champ.Libelle,
                    Style = (Style)FindResource("Libelle"),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0)
                };
                Grid.SetColumn(libelle, 0);

                var existe = _identifiantsDns.TryGetValue(champ.Cle, out var valeur) &&
                             !string.IsNullOrWhiteSpace(valeur);

                // Un secret n'est jamais réaffiché en clair : le champ reste vide, et
                // une mention dit qu'une valeur est enregistrée. Laisser un champ vide
                // sans rien dire laissait croire qu'il n'y avait plus de jeton.
                var boite = new TextBox
                {
                    Style = (Style)FindResource("ChampParametre"),
                    Text = champ.Secret
                        ? ""
                        : existe ? valeur : champ.Defaut
                };
                Grid.SetColumn(boite, 1);

                grille.Children.Add(libelle);
                grille.Children.Add(boite);

                if (champ.Secret && existe)
                {
                    var mention = new TextBlock
                    {
                        Text = LanguageManager.Get("enregistré") ?? "enregistré",
                        Foreground = (Brush)FindResource("Succes"),
                        FontSize = 11,
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(8, 0, 0, 0)
                    };
                    Grid.SetColumn(mention, 2);
                    grille.Children.Add(mention);

                    boite.ToolTip = LanguageManager.Get("Laissez vide pour conserver la valeur enregistrée.")
                                    ?? "Laissez vide pour conserver la valeur enregistrée.";
                }

                PanneauChampsDns.Children.Add(grille);

                _champsDns[champ.Cle] = boite;
            }

            // Le fournisseur ne fournit plus d adresse : le jeton s obtient dans son
            // espace client, et l explication vaut pour les sept.
            txtHttpsAide.Text = LanguageManager.Get(
                "Le jeton autorise MCEMonitor à écrire dans la zone DNS de votre domaine : c’est lui qui crée les enregistrements et permet d’obtenir le certificat sans ouvrir de port. Il se crée dans l’espace client de votre fournisseur de nom de domaine, avec les droits de lecture et d’écriture sur la zone. Il est chiffré sur cette machine et n’est jamais réaffiché.")
                ?? "Le jeton autorise MCEMonitor à écrire dans la zone DNS de votre domaine.";
        }

        /// <summary>Reporte les valeurs affichées dans le dictionnaire d identifiants.</summary>
        private void EnregistrerChampsAffiches()
        {
            foreach (var (cle, boite) in _champsDns)
            {
                string saisie = boite.Text.Trim();

                // Un champ secret laissé vide conserve la valeur déjà enregistrée :
                // c'est le comportement attendu d'un mot de passe, et cela évite
                // d'effacer un jeton en passant simplement sur l'onglet.
                if (saisie.Length == 0 && _identifiantsDns.TryGetValue(cle, out var ancienne) &&
                    !string.IsNullOrWhiteSpace(ancienne))
                    continue;

                _identifiantsDns[cle] = saisie;
            }
        }

        private void ChkHttpsActif_Changed(object sender, RoutedEventArgs e)
        {
            // Cocher ne déclenche aucun contrôle : la vérification a lieu à
            // l enregistrement, sinon une case qu on recoche se décocherait aussitôt
            // et l on ne pourrait plus rien corriger.
            AppliquerGrisageHttps();
        }

        /// <summary>Décoché : tout le reste du module est grisé.</summary>
        private void AppliquerGrisageHttps()
        {
            bool actif = chkHttpsActif.IsChecked == true;

            GroupeHttpsDomaine.IsEnabled     = actif;
            GroupeHttpsCertificat.IsEnabled  = actif;
            GroupeHttpsPasserelle.IsEnabled  = actif;

            // Un voile par-dessus chaque encart : grisé, le contenu pouvait encore
            // sembler lisible. Le voile dit d un coup d œil que rien n est modifiable.
            VoileHttpsDomaine.Visibility    = actif ? Visibility.Collapsed : Visibility.Visible;
            VoileHttpsCertificat.Visibility = actif ? Visibility.Collapsed : Visibility.Visible;
            VoileHttpsPasserelle.Visibility = actif ? Visibility.Collapsed : Visibility.Visible;

            // Les commandes de passerelle vivent en pied d onglet, hors des encarts :
            // elles ont leur propre voile, sans couvrir Enregistrer.
            VoileCommandes.Visibility = actif ? Visibility.Collapsed : Visibility.Visible;

            // Un module non publié garde sa saisie, mais ne sert à rien : le
            // sous-domaine et le port sont grisés, sans être effacés.
            GriserModule(chkHttpsPublierNetMonitor,   txtHttpsSousNet,    txtHttpsCibleNet);
            GriserModule(chkHttpsPublierRomMonitor,   txtHttpsSousRom,    txtHttpsCibleRom);
            GriserModule(chkHttpsPublierSystemMonitor, txtHttpsSousSystem, txtHttpsCibleSystem);
            GriserModule(chkHttpsPublierMediaMonitor, txtHttpsSousMedia,  txtHttpsCibleMedia);

            // Décocher l'accès distant désactive le DDNS : la tâche planifiée est
            // supprimée à l'enregistrement, mais la case resterait cochée et
            // laisserait croire le contraire.
            if (!actif)
                chkHttpsDdns.IsChecked = false;

            // Les commandes vivent en pied d'onglet, hors des cartes : elles doivent
            // être grisées comme le reste du module.
            _ = RafraichirEtatPasserelleAsync();
        }

        private static void GriserModule(System.Windows.Controls.CheckBox? caseModule,
                                         params System.Windows.FrameworkElement[] champs)
        {
            bool publie = caseModule?.IsChecked == true;

            foreach (var champ in champs)
            {
                if (champ == null) continue;

                // Le sous-domaine n est plus saisissable : griser suffit.
                champ.IsEnabled = publie;
                champ.Opacity = publie ? 1 : 0.45;
            }
        }

        private void ChkHttpsPublier_Changed(object sender, RoutedEventArgs e) => AppliquerGrisageHttps();

        /// <summary>
        /// Ouvre la fenêtre des autres machines. La configuration passée porte les
        /// champs affichés — domaine et ports — pour que la détection et l'aperçu des
        /// adresses correspondent à ce que l'utilisateur voit, même non enregistré.
        /// </summary>
        private async void AutresServeurs_Click(object sender, RoutedEventArgs e)
        {
            var config = Partage.HttpsConfig.Charger();

            config.Domaine                   = txtHttpsDomaine.Text.Trim();
            config.CibleNetMonitor           = CibleLocale(txtHttpsCibleNet.Text);
            config.CibleRomMonitor           = CibleLocale(txtHttpsCibleRom.Text);
            config.CibleSystemMonitor        = CibleLocale(txtHttpsCibleSystem.Text);
            config.CibleMediaMonitor         = CibleLocale(txtHttpsCibleMedia.Text);
            config.ServeursSupplementaires   = _serveursSupplementaires;

            var serveursAvant = config.ServeursSupplementaires.ToList();

            var fenetre = new FenetreAutresServeurs(config) { Owner = this };

            if (fenetre.ShowDialog() != true)
                return;

            _serveursSupplementaires = fenetre.Serveurs;
            AfficherNombreServeurs();

            // Ce qui a réellement changé, et non un simple décompte : ajout,
            // retrait, port modifié, adresse corrigée.
            JournaliserServeurs(serveursAvant, _serveursSupplementaires);

            // La fenêtre a son propre bouton « Enregistrer » : personne ne devine
            // qu il faut ensuite descendre jusqu au bas de l onglet pour un second
            // enregistrement. La liste est donc écrite tout de suite.
            var enregistree = Partage.HttpsConfig.Charger();
            enregistree.ServeursSupplementaires = _serveursSupplementaires;

            // Les champs affichés priment sur le fichier : l aperçu de la fenêtre les
            // utilisait, le Caddyfile doit s accorder avec ce qu on vient de voir.
            enregistree.Domaine            = txtHttpsDomaine.Text.Trim();
            enregistree.CibleNetMonitor    = CibleLocale(txtHttpsCibleNet.Text);
            enregistree.CibleRomMonitor    = CibleLocale(txtHttpsCibleRom.Text);
            enregistree.CibleSystemMonitor = CibleLocale(txtHttpsCibleSystem.Text);
            enregistree.CibleMediaMonitor  = CibleLocale(txtHttpsCibleMedia.Text);

            enregistree.Enregistrer();

            // Et le Caddyfile est régénéré dans la foulée : sans cela, Caddy continue
            // de servir les anciens sites, et les nouveaux noms répondent dans le vide
            // alors que leurs enregistrements A viennent d être créés.
            try
            {
                if (enregistree.Actif && Partage.GenerateurCaddyfile.Ecrire(enregistree))
                {
                    if (await Partage.GestionnairePasserelle.EstEnMarcheAsync())
                    {
                        await Partage.GestionnairePasserelle.RechargerAsync();
                        CoreLog.Info("HTTPS", "Passerelle rechargée avec les nouveaux sites.");
                    }
                }
            }
            catch (Exception ex)
            {
                CoreLog.Warn("HTTPS", $"Caddyfile non régénéré : {ex.Message}");
            }

            // Les enregistrements A tout de suite : un nom publié sans enregistrement
            // est appris comme inexistant par le routeur, qui le retient vingt-quatre
            // heures. Attendre le quart d heure de la tâche coûte une journée d accès.
            bool ddnsActif = enregistree.Actif && enregistree.Ddns
                             && Partage.GenerateurCaddyfile.Sites(enregistree).Count > 0;

            string? bilanDns = await MettreAJourDnsAsync(ddnsActif);

            if (bilanDns != null)
            {
                Boite.Show(this, bilanDns,
                    LanguageManager.Get("Accès distant") ?? "Accès distant",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            }

            // Une machine retirée laisse ses noms dans la zone : ils pointent toujours
            // vers cette IP, mais Caddy ne les sert plus. Le nom se déduisant de la
            // machine, on sait exactement lesquels lui appartenaient — et on ne propose
            // que ceux-là.
            await ProposerSuppressionDnsAsync(serveursAvant, enregistree);

            int modules = _serveursSupplementaires.Sum(s => s.Modules.Count);

            CoreLog.Info("HTTPS", $"Autres serveurs : {_serveursSupplementaires.Count} machine(s), {modules} module(s) enregistré(s).");
        }

        /// <summary>
        /// Propose de supprimer les noms DNS des machines qui viennent de quitter la
        /// liste. Le nom d'un module se déduit de la machine — préfixe-machine — donc
        /// on sait exactement ce qu'elle avait : rien n'est deviné, et aucun autre
        /// enregistrement de la zone n'est concerné.
        /// </summary>
        private async Task ProposerSuppressionDnsAsync(
            List<Partage.ServeurSupplementaire> avant,
            Partage.HttpsConfig config)
        {
            var retirees = avant
                .Where(a => !_serveursSupplementaires.Any(n =>
                    string.Equals(n.Machine, a.Machine, StringComparison.OrdinalIgnoreCase)))
                .ToList();

            if (retirees.Count == 0) return;

            string domaine = config.Domaine.Trim().TrimEnd('.').ToLowerInvariant();

            var noms = retirees
                .SelectMany(s => s.Modules.Select(m =>
                    ($"{Partage.GenerateurCaddyfile.Slug(m.Module)}-{Partage.GenerateurCaddyfile.Slug(s.Machine)}",
                     s.Machine)))
                .DistinctBy(x => x.Item1, StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (noms.Count == 0) return;

            string liste = string.Join("\n", noms.Select(n =>
                domaine.Length > 0 ? $"  • {n.Item1}.{domaine}" : $"  • {n.Item1}"));

            string machines = string.Join(", ", retirees.Select(r => r.Machine));

            var choix = Boite.Show(this,
                string.Format(LanguageManager.Get("Machine retirée : {0}.\n\n")
                                  ?? "Machine retirée : {0}.\n\n", machines) +
                (LanguageManager.Get("Ses noms DNS sont encore dans la zone, et pointent vers cette IP sans que la passerelle ne les serve plus.\n\n")
                    ?? "Ses noms DNS sont encore dans la zone, et pointent vers cette IP sans que la passerelle ne les serve plus.\n\n") +
                liste + "\n\n" +
                (LanguageManager.Get("Les supprimer ?")
                    ?? "Les supprimer ?"),
                LanguageManager.Get("Noms DNS de la machine retirée") ?? "Noms DNS de la machine retirée",
                MessageBoxButton.YesNo, MessageBoxImage.Question);

            if (choix != MessageBoxResult.Yes) return;

            try
            {
                var journal = new List<string>();

                var supprimes = await Partage.GestionnaireDdns.SupprimerAsync(
                    noms.Select(n => n.Item1),
                    new Progress<string>(ligne => journal.Add(ligne)),
                    System.Threading.CancellationToken.None);

                foreach (string ligne in journal)
                    CoreLog.Info("DDNS", ligne);

                Boite.Show(this,
                    string.Format(LanguageManager.Get("{0} enregistrement(s) DNS supprimé(s).")
                                  ?? "{0} enregistrement(s) DNS supprimé(s).", supprimes.Count),
                    LanguageManager.Get("Accès distant") ?? "Accès distant",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                CoreLog.Warn("DDNS", "Suppression : " + ex.Message);

                Boite.Show(this,
                    (LanguageManager.Get("Suppression DNS impossible :") ?? "Suppression DNS impossible :")
                        + " " + ex.Message,
                    LanguageManager.Get("Accès distant") ?? "Accès distant",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        /// <summary>
        /// Crée les enregistrements A manquants tout de suite, au lieu d attendre le
        /// quart d heure de la tâche planifiée. Un nom publié sans enregistrement est
        /// appris comme inexistant par le routeur, qui le retient ensuite vingt-quatre
        /// heures : c est une journée d accès perdue pour une minute d attente.
        /// Renvoie le bilan à montrer, ou null quand il n y a rien à signaler.
        /// </summary>
        private static async Task<string?> MettreAJourDnsAsync(bool ddnsActif)
        {
            if (!ddnsActif) return null;

            try
            {
                var journal = new List<string>();

                int modifies = await Partage.GestionnaireDdns.MettreAJourAsync(
                    new Progress<string>(ligne => journal.Add(ligne)),
                    System.Threading.CancellationToken.None);

                foreach (string ligne in journal)
                    CoreLog.Info("DDNS", ligne);

                if (modifies == 0) return null;

                return string.Format(
                    LanguageManager.Get("Création de {0} enregistrement(s) DNS.")
                        ?? "Création de {0} enregistrement(s) DNS.",
                    modifies);
            }
            catch (Exception ex)
            {
                CoreLog.Error("DDNS", "Mise à jour immédiate : " + ex.Message);

                return string.Format(
                    LanguageManager.Get("Mise à jour DNS impossible : {0}")
                        ?? "Mise à jour DNS impossible : {0}",
                    ex.Message);
            }
        }

        /// <summary>Le bouton porte le nombre de machines déclarées, pour ne pas les oublier.</summary>
        private void AfficherNombreServeurs()
        {
            string libelle = LanguageManager.Get("Autres serveurs") ?? "Autres serveurs";
            int nombre = _serveursSupplementaires.Count;

            BoutonAutresServeurs.Content = nombre == 0 ? libelle : $"{libelle} ({nombre})";
        }

        /// <summary>
        /// Décrit les changements apportés aux autres machines : ajout, retrait,
        /// adresse ou port modifiés. Un simple décompte ne disait pas ce qui avait bougé.
        /// </summary>
        private static void JournaliserServeurs(List<Partage.ServeurSupplementaire> anciens,
                                                List<Partage.ServeurSupplementaire> nouveaux)
        {
            foreach (var serveur in nouveaux)
            {
                var ancien = anciens.FirstOrDefault(s =>
                    string.Equals(s.Machine, serveur.Machine, StringComparison.OrdinalIgnoreCase));

                if (ancien == null)
                {
                    CoreLog.Info("HTTPS", $"Machine ajoutée : {serveur.Machine} ({serveur.Ip}) — {DecrireModules(serveur)}.");
                    continue;
                }

                if (!string.Equals(ancien.Ip, serveur.Ip, StringComparison.Ordinal))
                    CoreLog.Info("HTTPS", $"Machine {serveur.Machine} : adresse {ancien.Ip} → {serveur.Ip}.");

                foreach (var module in serveur.Modules)
                {
                    var avant = ancien.Modules.FirstOrDefault(m =>
                        string.Equals(m.Module, module.Module, StringComparison.OrdinalIgnoreCase));

                    if (avant == null)
                        CoreLog.Info("HTTPS", $"Machine {serveur.Machine} : {module.Module} ajouté (port {module.Port}).");
                    else if (avant.Port != module.Port)
                        CoreLog.Info("HTTPS", $"Machine {serveur.Machine} : {module.Module} port {avant.Port} → {module.Port}.");
                }

                foreach (var avant in ancien.Modules)
                    if (!serveur.Modules.Any(m => string.Equals(m.Module, avant.Module, StringComparison.OrdinalIgnoreCase)))
                        CoreLog.Info("HTTPS", $"Machine {serveur.Machine} : {avant.Module} retiré (port {avant.Port}).");
            }

            foreach (var ancien in anciens)
                if (!nouveaux.Any(s => string.Equals(s.Machine, ancien.Machine, StringComparison.OrdinalIgnoreCase)))
                    CoreLog.Info("HTTPS", $"Machine retirée : {ancien.Machine} ({ancien.Ip}).");
        }

        private static string DecrireModules(Partage.ServeurSupplementaire serveur)
            => serveur.Modules.Count == 0
                ? "aucun module"
                : string.Join(", ", serveur.Modules.Select(m => $"{m.Module} {m.Port}"));

        /// <summary>Valeur conservée, ou le nom par défaut si elle est vide.</summary>
        private static string ValeurOuDefaut(string valeur, string defaut)
            => string.IsNullOrWhiteSpace(valeur) ? defaut : valeur.Trim();

        /// <summary>
        /// Affiche les adresses complètes des quatre modules. Le sous-domaine n est plus
        /// saisi : il suit le domaine, sans risque de faute de frappe dans un nom.
        /// </summary>
        private void AfficherSousDomaines()
        {
            string domaine = txtHttpsDomaine.Text.Trim().TrimEnd('.').ToLowerInvariant();

            txtHttpsSousNet.Text    = Adresse(_sousNet, domaine);
            txtHttpsSousRom.Text    = Adresse(_sousRom, domaine);
            txtHttpsSousSystem.Text = Adresse(_sousSystem, domaine);
            txtHttpsSousMedia.Text  = Adresse(_sousMedia, domaine);
        }

        private static string Adresse(string sous, string domaine)
        {
            string valeur = (sous ?? "").Trim();

            if (valeur.Length == 0) return "";
            if (domaine.Length == 0) return valeur;

            return valeur.EndsWith("." + domaine, StringComparison.Ordinal) ? valeur : $"{valeur}.{domaine}";
        }

        /// <summary>Signale un texte qui a changé, et rien s il est identique.</summary>
        private static void ComparerTexte(string libelle, string avant, string apres)
        {
            if (!string.Equals((avant ?? "").Trim(), (apres ?? "").Trim(), StringComparison.OrdinalIgnoreCase))
                CoreLog.Info("HTTPS", $"{libelle} : « {avant} » → « {apres} ».");
        }

        private static void ComparerBooleen(string libelle, bool avant, bool apres)
        {
            if (avant != apres)
                CoreLog.Info("HTTPS", $"{libelle} : {(avant ? "activé" : "désactivé")} → {(apres ? "activé" : "désactivé")}.");
        }

        /// <summary>Publication et port d un module de cette machine.</summary>
        private static void ComparerModule(string module, bool avantPublie, bool apresPublie,
                                           string avantCible, string apresCible)
        {
            if (avantPublie != apresPublie)
                CoreLog.Info("HTTPS", $"{module} : {(apresPublie ? "publié" : "non publié")}.");

            string avantPort = PortDeCible(avantCible);
            string apresPort = PortDeCible(apresCible);

            if (!string.Equals(avantPort, apresPort, StringComparison.Ordinal))
                CoreLog.Info("HTTPS", $"{module} : port {avantPort} → {apresPort}.");
        }

        /// <summary>
        /// Le port d'une cible « 127.0.0.1:14000 ». L'hôte n'est plus saisi : les
        /// modules de cette machine sont joints sur 127.0.0.1, les autres passant
        /// par la fenêtre des autres serveurs.
        /// </summary>
        private static string PortDeCible(string cible)
        {
            string valeur = (cible ?? "").Trim();
            int deuxPoints = valeur.LastIndexOf(':');

            return deuxPoints >= 0 ? valeur.Substring(deuxPoints + 1).Trim() : valeur;
        }

        /// <summary>Cible de la passerelle : cette machine, au port indiqué.</summary>
        private static string CibleLocale(string port)
        {
            string valeur = (port ?? "").Trim();

            if (valeur.Length == 0) return "";

            // Tolère une saisie « hôte:port », au cas où elle viendrait d'une
            // configuration antérieure.
            return valeur.Contains(':') ? valeur : $"127.0.0.1:{valeur}";
        }

        /// <summary>
        /// Vérifie qu aucune autre machine ne détient déjà la passerelle du domaine.
        /// Renvoie faux si l utilisateur refuse de prendre le relais : l accès distant
        /// est alors décoché, et rien n est enregistré.
        /// </summary>
        private async Task<bool> VerifierProprietaireAsync(Partage.HttpsConfig config)
        {
            // Si la passerelle de cette machine tourne déjà, il n y a rien à vérifier :
            // c est elle qui répond au nom de domaine, et l activation la concerne.
            if (await Partage.GestionnairePasserelle.EstEnMarcheAsync())
                return true;

            // Le couple nom + port est-il déjà pris ? Un nom différent, ou un port
            // différent, suffisent à cohabiter : c est le couple qui est unique.
            if (await PortDejaOccupeAsync(config))
            {
                // Pas de décochage d office : la case disparaîtrait sans laisser le
                // temps de corriger. On propose plutôt de désactiver le module.
                var reponse = Boite.Show(this,
                    (LanguageManager.Get("Le nom de domaine et le port sont déjà utilisés dans votre LAN.\n\nVous devez changer le nom de domaine et le port, puis enregistrer à nouveau.")
                     ?? "Le nom de domaine et le port sont déjà utilisés dans votre LAN. Vous devez changer le nom de domaine et le port, puis enregistrer à nouveau.")
                    + "\n\n"
                    + (LanguageManager.Get("Souhaitez-vous désactiver le module ?")
                       ?? "Souhaitez-vous désactiver le module ?"),
                    LanguageManager.Get("Passerelle déjà active") ?? "Passerelle déjà active",
                    MessageBoxButton.YesNo, MessageBoxImage.Warning);

                if (reponse == MessageBoxResult.Yes)
                {
                    // Désactivation demandée : on repart des valeurs par défaut. Les
                    // sous-domaines et les ports sont calculés, rien n est perdu à les
                    // réinitialiser — les identifiants du fournisseur, eux, sont conservés.
                    chkHttpsActif.IsChecked = false;
                    txtHttpsDomaine.Text = "";

                    _sousNet    = "netmonitor";
                    _sousRom    = "rommonitor";
                    _sousSystem = "systemmonitor";
                    _sousMedia  = "mediamonitor";

                    txtHttpsCibleNet.Text    = "14000";
                    txtHttpsCibleRom.Text    = "12000";
                    txtHttpsCibleSystem.Text = "13000";
                    txtHttpsCibleMedia.Text  = "11000";

                    AfficherSousDomaines();
                    AppliquerGrisageHttps();

                    config.Actif             = false;
                    config.Domaine           = "";
                    config.SousNetMonitor    = _sousNet;
                    config.SousRomMonitor    = _sousRom;
                    config.SousSystemMonitor = _sousSystem;
                    config.SousMediaMonitor  = _sousMedia;
                    config.CibleNetMonitor    = CibleLocale(txtHttpsCibleNet.Text);
                    config.CibleRomMonitor    = CibleLocale(txtHttpsCibleRom.Text);
                    config.CibleSystemMonitor = CibleLocale(txtHttpsCibleSystem.Text);
                    config.CibleMediaMonitor  = CibleLocale(txtHttpsCibleMedia.Text);

                    CoreLog.Warn("HTTPS", "Module désactivé après conflit de nom et de port : domaine vidé, ports et sous-domaines par défaut.");
                    return true;
                }

                CoreLog.Warn("HTTPS", "Enregistrement refusé : nom et port déjà utilisés sur le réseau local.");
                return false;
            }

            return true;
        }

        /// <summary>
        /// Le couple nom + port répond-il déjà ? Une réponse, même avec un certificat
        /// refusé, signifie qu un serveur occupe cette adresse : une autre machine
        /// publie. Ne demande ni jeton, ni accès à la zone.
        /// </summary>
        private static async Task<bool> PortDejaOccupeAsync(Partage.HttpsConfig config)
        {
            var sites = Partage.GenerateurCaddyfile.Sites(config);
            if (sites.Count == 0) return false;

            string hote = sites[0].Hote;
            int port = config.Port > 0 ? config.Port : 443;
            string url = $"https://{hote}:{port}/";

            // Le certificat est ignoré volontairement : il s agit de savoir si quelque
            // chose écoute, pas si ce quelque chose présente le bon certificat.
            var handler = new System.Net.Http.HttpClientHandler
            {
                ServerCertificateCustomValidationCallback = (_, _, _, _) => true
            };

            try
            {
                using var client = new System.Net.Http.HttpClient(handler)
                {
                    Timeout = TimeSpan.FromSeconds(4)
                };

                using var reponse = await client.GetAsync(url);

                CoreLog.Warn("HTTPS", $"{hote}:{port} répond déjà (HTTP {(int)reponse.StatusCode}) : nom et port occupés.");
                return true;
            }
            catch (Exception ex)
            {
                CoreLog.Info("HTTPS", $"{hote}:{port} ne répond pas : libre ({ex.Message}).");
                return false;
            }
        }

        private static async Task EcrireMarqueurAsync(Partage.HttpsConfig config)
        {
            try
            {
                await Partage.GestionnaireMarqueur.EcrireAsync(config, System.Threading.CancellationToken.None);
            }
            catch (Exception ex)
            {
                CoreLog.Warn("HTTPS", $"Marqueur de passerelle non écrit : {ex.Message}");
            }
        }

        private static async Task SupprimerMarqueurAsync(Partage.HttpsConfig config)
        {
            try
            {
                await Partage.GestionnaireMarqueur.SupprimerAsync(config, System.Threading.CancellationToken.None);
            }
            catch (Exception ex)
            {
                CoreLog.Warn("HTTPS", $"Marqueur de passerelle non effacé : {ex.Message}");
            }
        }

        private async void EnregistrerHttps_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                int port = 443;
                if (!int.TryParse(txtHttpsPort.Text.Trim(), out port) || port < 1 || port > 65535)
                {
                    Boite.Show(this,
                        LanguageManager.Get("Port invalide : entier entre 1 et 65535.") ?? "Port invalide : entier entre 1 et 65535.",
                        LanguageManager.Get("Valeur invalide") ?? "Valeur invalide",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                var avant  = Partage.HttpsConfig.Charger();
                var config = Partage.HttpsConfig.Charger();

                config.Actif             = chkHttpsActif.IsChecked == true;
                config.Ddns              = chkHttpsDdns.IsChecked == true;
                config.Domaine           = txtHttpsDomaine.Text.Trim();
                config.SousNetMonitor    = _sousNet;
                config.SousRomMonitor    = _sousRom;
                config.SousSystemMonitor = _sousSystem;
                config.SousMediaMonitor  = _sousMedia;

                config.PublierNetMonitor    = chkHttpsPublierNetMonitor.IsChecked == true;
                config.PublierRomMonitor    = chkHttpsPublierRomMonitor.IsChecked == true;
                config.PublierSystemMonitor = chkHttpsPublierSystemMonitor.IsChecked == true;
                config.PublierMediaMonitor  = chkHttpsPublierMediaMonitor.IsChecked == true;

                // Ce qui a changé, plutôt qu un simple « réglages enregistrés » : sans
                // cela, impossible de savoir ce qu on vient de modifier.
                ComparerBooleen("Accès distant", avant.Actif, config.Actif);
                ComparerBooleen("DDNS", avant.Ddns, config.Ddns);
                ComparerTexte("Domaine", avant.Domaine, config.Domaine);
                ComparerTexte("Fournisseur DNS", avant.Fournisseur, config.Fournisseur);
                ComparerTexte("Email du certificat", avant.Email, config.Email);

                if (avant.Port != config.Port)
                    CoreLog.Info("HTTPS", $"Port de la passerelle : {avant.Port} → {config.Port}.");

                ComparerModule("NetMonitor",    avant.PublierNetMonitor,    config.PublierNetMonitor,    avant.CibleNetMonitor,    config.CibleNetMonitor);
                ComparerModule("RomMonitor",    avant.PublierRomMonitor,    config.PublierRomMonitor,    avant.CibleRomMonitor,    config.CibleRomMonitor);
                ComparerModule("SystemMonitor", avant.PublierSystemMonitor, config.PublierSystemMonitor, avant.CibleSystemMonitor, config.CibleSystemMonitor);
                ComparerModule("MediaMonitor",  avant.PublierMediaMonitor,  config.PublierMediaMonitor,  avant.CibleMediaMonitor,  config.CibleMediaMonitor);
                config.CibleNetMonitor    = CibleLocale(txtHttpsCibleNet.Text);
                config.CibleRomMonitor    = CibleLocale(txtHttpsCibleRom.Text);
                config.CibleSystemMonitor = CibleLocale(txtHttpsCibleSystem.Text);
                config.CibleMediaMonitor  = CibleLocale(txtHttpsCibleMedia.Text);
                config.Fournisseur       = (cmbHttpsFournisseur.SelectedItem as Partage.FournisseurDns)?.Id ?? "cloudflare";
                config.Email             = txtHttpsEmail.Text.Trim();
                config.Port              = port;

                // Reprise depuis la fenêtre des autres serveurs.
                config.ServeursSupplementaires = _serveursSupplementaires;

                // Deux sites du même nom font échouer Caddy sur le fichier entier :
                // mieux vaut refuser ici, en nommant le coupable.
                string? conflit = Partage.GenerateurCaddyfile.Conflit(config);

                if (conflit != null)
                {
                    Boite.Show(this,
                        string.Format(LanguageManager.Get("Deux sites demandent le même nom : {0}. Corrigez l’un des deux sous-domaines.")
                                      ?? "Deux sites demandent le même nom : {0}. Corrigez l’un des deux sous-domaines.", conflit),
                        LanguageManager.Get("Conflit de nom") ?? "Conflit de nom",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                EnregistrerChampsAffiches();
                config.Identifiants = new Dictionary<string, string>(_identifiantsDns);

                // Le nom et le port ne doivent pas déjà être servis par une autre machine
                // du réseau : le contrôle a lieu ici, à l enregistrement, pour laisser le
                // temps de corriger sans que la case se décoche sous les doigts.
                if (config.Actif && !await VerifierProprietaireAsync(config))
                    return;

                config.Enregistrer();

                // La declaration suit l enregistrement : inutile de marquer le domaine
                // si le fichier n a pas pu etre ecrit.
                if (config.Actif)
                    await EcrireMarqueurAsync(config);
                else if (avant.Actif)
                    await SupprimerMarqueurAsync(config);

                CoreLog.Info("HTTPS", $"Réglages enregistrés (actif={config.Actif}, fournisseur={config.Fournisseur}, domaine={config.Domaine})");

                // L'outil qui obtient les certificats n'est pas livré avec la suite :
                // la configuration le réclame, et’il est téléchargé ici, une fois,
                // dans une fenêtre qui montre sa progression. Rien n'est demandé à
                // qui reste en HTTP.
                if (config.Actif && !Partage.TelechargeurLego.EstInstalle)
                {
                    var telechargement = new FenetreTelechargement { Owner = this };
                    telechargement.ShowDialog();

                    if (!telechargement.Reussi)
                    {
                        Boite.Show(this,
                            LanguageManager.Get("L’accès distant est enregistré, mais lego n’a pas pu être installé. Il sera redemandé au prochain enregistrement.")
                            ?? "L’accès distant est enregistré, mais lego n’a pas pu être installé. Il sera redemandé au prochain enregistrement.",
                            LanguageManager.Get("Accès distant") ?? "Accès distant",
                            MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }
                }

                // Même logique pour le certificat : avec un domaine et sans certificat,
                // la configuration le demande d'elle-même. Le défi étant DNS, aucun
                // enregistrement pointant vers la machine n'est encore nécessaire.
                if (config.Actif && !string.IsNullOrWhiteSpace(config.Domaine))
                {
                    var etat = Partage.GestionnaireCertificat.Lire(config.Domaine);

                    if (!etat.Present)
                    {
                        var obtention = new FenetreObtention(config) { Owner = this };
                        obtention.ShowDialog();

                        if (!obtention.Reussi)
                        {
                            Boite.Show(this,
                                LanguageManager.Get("L’accès distant est enregistré, mais le certificat n’a pas pu être obtenu.")
                                ?? "L’accès distant est enregistré, mais le certificat n’a pas pu être obtenu.",
                                LanguageManager.Get("Accès distant") ?? "Accès distant",
                                MessageBoxButton.OK, MessageBoxImage.Warning);
                        }
                    }
                }

                AfficherEtatCertificat();

                // Tâche de renouvellement : créée dès que l'accès distant est actif,
                // supprimée quand on le désactive. Sans elle, le certificat expirerait
                // au bout de quatre-vingt-dix jours sans que rien ne le signale.
                if (config.Actif && !string.IsNullOrWhiteSpace(config.Domaine))
                {
                    // Recréée à chaque enregistrement : une modification du code, comme
                    // l heure ou la politique d instances, s applique alors sans avoir à
                    // supprimer la tâche à la main.
                    string resultat = MCEMonitor.Utils.TaskSchedulerHelper.CreateCertRenewTask();
                    CoreLog.Info("HTTPS", "Tâche de renouvellement : " + resultat);
                }
                else if (MCEMonitor.Utils.TaskSchedulerHelper.CertRenewTaskExists())
                {
                    MCEMonitor.Utils.TaskSchedulerHelper.DeleteCertRenewTask();
                    CoreLog.Info("HTTPS", "Tâche de renouvellement supprimée (accès distant inactif).");
                }

                // Caddy sert le TLS : sans lui, la passerelle ne peut pas démarrer. Il
                // est téléchargé ici, comme lego, au moment où il devient nécessaire —
                // jamais pour qui reste en HTTP.
                if (config.Actif && Partage.GenerateurCaddyfile.Sites(config).Count > 0 &&
                    !Partage.TelechargeurCaddy.EstInstalle)
                {
                    var installation = new FenetreTelechargement(
                        LanguageManager.Get("Téléchargement de Caddy") ?? "Téléchargement de Caddy",
                        Partage.TelechargeurCaddy.InstallerAsync) { Owner = this };

                    installation.ShowDialog();

                    if (!installation.Reussi)
                    {
                        Boite.Show(this,
                            LanguageManager.Get("Caddy n a pas pu être installé : la passerelle ne pourra pas démarrer.")
                            ?? "Caddy n a pas pu être installé : la passerelle ne pourra pas démarrer.",
                            LanguageManager.Get("Accès distant") ?? "Accès distant",
                            MessageBoxButton.OK, MessageBoxImage.Warning);
                    }
                }

                // La passerelle doit reprendre au démarrage de la machine, sans quoi
                // les modules cesseraient d'être joignables après un redémarrage.
                bool aPublier = config.Actif && Partage.GenerateurCaddyfile.Sites(config).Count > 0;

                if (aPublier)
                {
                    // Recréée à chaque enregistrement, comme les deux autres : c est ce
                    // qui permet à une correction du code de s appliquer d elle-même.
                    string resultat = MCEMonitor.Utils.TaskSchedulerHelper.CreateCaddyTask();
                    CoreLog.Info("HTTPS", "Tâche de passerelle : " + resultat);
                }
                else if (MCEMonitor.Utils.TaskSchedulerHelper.CaddyTaskExists())
                {
                    MCEMonitor.Utils.TaskSchedulerHelper.DeleteCaddyTask();
                    CoreLog.Info("HTTPS", "Tâche de passerelle supprimée (rien à publier).");
                }

                // Le Caddyfile doit suivre les réglages, sinon les sites ajoutés ou
                // modifiés ne sont servis qu après un clic sur « Démarrer la passerelle »
                // — et les noms répondent dans le vide en attendant.
                if (aPublier)
                {
                    try
                    {
                        if (Partage.GenerateurCaddyfile.Ecrire(config)
                            && await Partage.GestionnairePasserelle.EstEnMarcheAsync())
                        {
                            await Partage.GestionnairePasserelle.RechargerAsync();
                            CoreLog.Info("HTTPS", "Passerelle rechargée.");
                        }
                    }
                    catch (Exception ex)
                    {
                        CoreLog.Warn("HTTPS", $"Caddyfile non régénéré : {ex.Message}");
                    }
                }

                // Supprimer la tâche ne suffit pas : la passerelle en cours continue de
                // publier des sites pour un accès qu'on vient de désactiver. Elle ne
                // s'arrêterait qu'au prochain redémarrage.
                if (!aPublier && await Partage.GestionnairePasserelle.EstEnMarcheAsync())
                {
                    await Partage.GestionnairePasserelle.ArreterAsync();
                    CoreLog.Info("HTTPS", "Passerelle arrêtée (accès distant désactivé).");
                }

                // Mise à jour de l'enregistrement A, seul rôle des quinze minutes.
                bool ddnsActif = config.Actif && config.Ddns && Partage.GenerateurCaddyfile.Sites(config).Count > 0;

                if (ddnsActif)
                {
                    string resultat = MCEMonitor.Utils.TaskSchedulerHelper.CreateDdnsTask();
                    CoreLog.Info("HTTPS", "Tâche de mise à jour DNS : " + resultat);
                }
                else if (MCEMonitor.Utils.TaskSchedulerHelper.DdnsTaskExists())
                {
                    MCEMonitor.Utils.TaskSchedulerHelper.DeleteDdnsTask();
                    CoreLog.Info("HTTPS", "Tâche de mise à jour DNS supprimée.");
                }

                // Et tout de suite, sans attendre le quart d heure : un nom publié sans
                // enregistrement est mémorisé comme inexistant par le routeur, qui le
                // retient ensuite vingt-quatre heures.
                string? bilanDns = await MettreAJourDnsAsync(ddnsActif);

                await RafraichirEtatPasserelleAsync();

                if (config.Actif)
                {
                    string message = LanguageManager.Get("Réglages de l’accès distant enregistrés.")
                                  ?? "Réglages de l’accès distant enregistrés.";

                    if (bilanDns != null)
                        message += "\n\n" + bilanDns;

                    Boite.Show(this, message,
                        LanguageManager.Get("Accès distant") ?? "Accès distant",
                        MessageBoxButton.OK, MessageBoxImage.Information);
                }
                else
                {
                    // Rien ne tourne plus, mais tout reste sur le disque : le dire
                    // évite de croire à un ménage complet, ou de s'étonner qu'un
                    // prochain démarrage ne redemande pas de certificat.
                    Boite.Show(this,
                        (LanguageManager.Get("Accès distant désactivé.") ?? "Accès distant désactivé.") + "\n\n"
                        + (LanguageManager.Get("Passerelle arrêtée, et les trois tâches planifiées supprimées : démarrage automatique, renouvellement du certificat, mise à jour des adresses IP.") ?? "Passerelle arrêtée, et les trois tâches planifiées supprimées : démarrage automatique, renouvellement du certificat, mise à jour des adresses IP.") + "\n\n"
                        + (LanguageManager.Get("Restent sur ce disque, non supprimés :") ?? "Restent sur ce disque, non supprimés :") + "\n"
                        + "  • " + Partage.GestionnaireCertificat.DossierCerts
                        + "  " + (LanguageManager.Get("(certificat, clé, compte ACME)") ?? "(certificat, clé, compte ACME)") + "\n"
                        + "  • " + Partage.GenerateurCaddyfile.CheminCaddyfile + "\n"
                        + "  • " + Partage.TelechargeurLego.CheminLego + "\n"
                        + "  • " + Partage.TelechargeurCaddy.CheminCaddy + "\n\n"
                        + (LanguageManager.Get("Supprimez le dossier Certs pour qu’un prochain démarrage demande un nouveau certificat.") ?? "Supprimez le dossier Certs pour qu’un prochain démarrage demande un nouveau certificat."),
                        LanguageManager.Get("Accès distant") ?? "Accès distant",
                        MessageBoxButton.OK, MessageBoxImage.Information);
                }
            }
            catch (Exception ex)
            {
                Boite.Show(this, (LanguageManager.Get("Erreur :") ?? "Erreur :") + " " + ex.Message,
                    LanguageManager.Get("Accès distant") ?? "Accès distant",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        /// <summary>
        /// Affiche l'état du certificat dans la carte Passerelle : son absence, sa
        /// provenance, sa date d'expiration et les jours restants.
        /// </summary>
        private void AfficherEtatCertificat()
        {
            if (string.IsNullOrWhiteSpace(txtHttpsDomaine.Text))
            {
                txtHttpsEtat.Text = LanguageManager.Get("Passerelle à l’arrêt") ?? "Passerelle à l’arrêt";
                return;
            }

            var etat = Partage.GestionnaireCertificat.Lire(txtHttpsDomaine.Text);

            if (!etat.Present)
            {
                txtHttpsEtat.Text = LanguageManager.Get("Aucun certificat installé") ?? "Aucun certificat installé";
                return;
            }

            string modele = LanguageManager.Get("Certificat {0} — expire le {1} ({2} jours)")
                            ?? "Certificat {0} — expire le {1} ({2} jours)";

            txtHttpsEtat.Text = string.Format(modele, etat.Emetteur, etat.ExpireLe.ToString("dd/MM/yyyy"), etat.JoursRestants);
        }

        /// <summary>
        /// Affiche l'état de la passerelle dans la carte : en marche, ou à l'arrêt.
        /// Les deux boutons sont activés selon cet état, pour éviter de démarrer
        /// deux fois ou d'arrêter ce qui ne tourne pas.
        /// </summary>
        /// <summary>
        /// Met l'état de la passerelle à jour, sans bloquer l'interface.
        ///
        /// Au démarrage, la version synchrone retardait l'ouverture de la fenêtre :
        /// l'API de Caddy était interrogée sur le thread de l'interface, avec deux
        /// secondes de délai possible. On affiche d'abord ce qu'on sait, et l'état
        /// réel arrive quand il arrive.
        /// </summary>
        /// <summary>
        /// Démarre la surveillance de l'onglet HTTPS : un rafraîchissement immédiat,
        /// puis un toutes les cinq secondes. Le tick est sur le thread de l'interface,
        /// qui est aussi celui que touche l'affichage : rien à synchroniser.
        /// </summary>
        private void DemarrerVeillePasserelle()
        {
            if (_minuteurPasserelle == null)
            {
                _minuteurPasserelle = new System.Windows.Threading.DispatcherTimer
                {
                    Interval = TimeSpan.FromSeconds(5)
                };

                _minuteurPasserelle.Tick += async (_, _) =>
                {
                    // Un seul appel à la fois : deux requêtes qui se croisent
                    // pourraient afficher le résultat de la plus lente.
                    if (_rafraichissementPasserelle) return;

                    _rafraichissementPasserelle = true;

                    try
                    {
                        await RafraichirEtatPasserelleAsync();
                        await AfficherEtatModulesAsync();
                    }
                    catch { }
                    finally { _rafraichissementPasserelle = false; }
                };
            }

            _ = RafraichirEtatPasserelleAsync();
            _ = AfficherEtatModulesAsync();
            _minuteurPasserelle.Start();
        }

        /// <summary>
        /// Marque verte devant chaque module de cette machine, comme dans la fenêtre des
        /// autres serveurs : il répond sur son port.
        /// </summary>
        private async Task AfficherEtatModulesAsync()
        {
            var essais = new (System.Windows.Controls.TextBlock Marque, string Cible)[]
            {
                (MarqueHttpsNet,    txtHttpsCibleNet.Text),
                (MarqueHttpsRom,    txtHttpsCibleRom.Text),
                (MarqueHttpsSystem, txtHttpsCibleSystem.Text),
                (MarqueHttpsMedia,  txtHttpsCibleMedia.Text)
            };

            await Task.WhenAll(essais.Select(async essai =>
            {
                bool vivant = await ModuleRepondAsync(essai.Cible);
                essai.Marque.Text = vivant ? "✔" : "";
            }));
        }

        /// <summary>
        /// Le module répond-il sur son port ? Un 401 prouve qu il est là et protégé ;
        /// un 200 signale un module sans authentification. Le reste est un silence.
        /// </summary>
        private static async Task<bool> ModuleRepondAsync(string cible)
        {
            if (!int.TryParse(PortDeCible(cible), out int port) || port <= 0) return false;

            try
            {
                using var client = new System.Net.Http.HttpClient
                {
                    Timeout = TimeSpan.FromSeconds(1)
                };

                using var reponse = await client.GetAsync($"http://127.0.0.1:{port}/api/summary");

                return reponse.StatusCode == System.Net.HttpStatusCode.Unauthorized
                       || reponse.IsSuccessStatusCode;
            }
            catch
            {
                return false;
            }
        }

        private void ArreterVeillePasserelle() => _minuteurPasserelle?.Stop();

        private void AfficherPastillePasserelle(bool actif, bool enMarche)
        {
            // Mêmes teintes que la pastille SMTP de l onglet Email, pour que deux
            // états qui veulent dire la même chose se ressemblent.
            if (!actif)
            {
                PastillePasserelle.Fill = new System.Windows.Media.SolidColorBrush(
                    System.Windows.Media.Color.FromRgb(160, 160, 160));
                PastillePasserelle.ToolTip = LanguageManager.Get("Accès distant désactivé")
                                            ?? "Accès distant désactivé";
                return;
            }

            if (enMarche)
            {
                PastillePasserelle.Fill = new System.Windows.Media.SolidColorBrush(
                    System.Windows.Media.Color.FromRgb(76, 175, 80));
                PastillePasserelle.ToolTip = LanguageManager.Get("Passerelle en marche")
                                            ?? "Passerelle en marche";
                return;
            }

            // Ambre : l'accès est voulu, mais Caddy ne répond pas.
            PastillePasserelle.Fill = new System.Windows.Media.SolidColorBrush(
                System.Windows.Media.Color.FromRgb(230, 150, 30));
            PastillePasserelle.ToolTip = LanguageManager.Get("Passerelle à l’arrêt")
                                        ?? "Passerelle à l’arrêt";
        }

        private async Task RafraichirEtatPasserelleAsync()
        {
            bool actif = chkHttpsActif.IsChecked == true;

            // Avant la réponse, l'affichage ne prétend rien de faux : on montre
            // l'état logique du module, sans interroger Caddy.
            if (!actif)
            {
                txtHttpsEtat.Text = LanguageManager.Get("Accès distant désactivé") ?? "Accès distant désactivé";
                txtHttpsEtat.Foreground = new System.Windows.Media.SolidColorBrush(
                    System.Windows.Media.Color.FromRgb(160, 160, 160));

                AfficherPastillePasserelle(false, false);
                BoutonDemarrerPasserelle.IsEnabled = false;
                BoutonArreterPasserelle.IsEnabled  = false;
                BoutonDemarrerPasserelle.Opacity = 0.4;
                BoutonArreterPasserelle.Opacity  = 0.4;
                return;
            }

            bool enMarche = await Partage.GestionnairePasserelle.EstEnMarcheAsync();

            txtHttpsEtat.Text = enMarche
                ? (LanguageManager.Get("Passerelle en marche") ?? "Passerelle en marche")
                : (LanguageManager.Get("Passerelle à l’arrêt") ?? "Passerelle à l’arrêt");

            // Le texte prend la même couleur que la pastille : un état en marche se lit
            // en vert, un état interrompu en ambre.
            txtHttpsEtat.Foreground = new System.Windows.Media.SolidColorBrush(
                enMarche ? System.Windows.Media.Color.FromRgb(76, 175, 80)
                         : System.Windows.Media.Color.FromRgb(230, 150, 30));

            AfficherPastillePasserelle(true, enMarche);

            // Une seule commande proposée selon l'état, et sa couleur dit l'action :
            // vert pour démarrer, rouge pour arrêter.
            BoutonDemarrerPasserelle.IsEnabled = !enMarche;
            BoutonArreterPasserelle.IsEnabled  = enMarche;

            BoutonDemarrerPasserelle.Opacity = enMarche ? 0.4 : 1;
            BoutonArreterPasserelle.Opacity  = enMarche ? 1 : 0.4;
        }

        private async void DemarrerPasserelle_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                BoutonDemarrerPasserelle.IsEnabled = false;

                await Partage.GestionnairePasserelle.DemarrerAsync();
                await RafraichirEtatPasserelleAsync();
            }
            catch (Exception ex)
            {
                Boite.Show(this,
                    (LanguageManager.Get("La passerelle n’a pas pu démarrer :") ?? "La passerelle n’a pas pu démarrer :")
                    + "\n" + ex.Message,
                    LanguageManager.Get("Accès distant") ?? "Accès distant",
                    MessageBoxButton.OK, MessageBoxImage.Warning);

                await RafraichirEtatPasserelleAsync();
            }
        }

        private async void ArreterPasserelle_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                BoutonArreterPasserelle.IsEnabled = false;

                await Partage.GestionnairePasserelle.ArreterAsync();
                await RafraichirEtatPasserelleAsync();
            }
            catch (Exception ex)
            {
                Boite.Show(this, ex.Message,
                    LanguageManager.Get("Accès distant") ?? "Accès distant",
                    MessageBoxButton.OK, MessageBoxImage.Warning);

                await RafraichirEtatPasserelleAsync();
            }
        }

        private void ChargerConfigArret()
        {
            if (File.Exists(FichierConfigArret))
            {
                int heure = 1, minute = 30;
                string mode = ModeVeille;

                foreach (string ligne in File.ReadAllLines(FichierConfigArret))
                {
                    if (ligne.StartsWith("Hour=", StringComparison.Ordinal) && int.TryParse(ligne[5..], out int h))
                        heure = h;
                    else if (ligne.StartsWith("Minute=", StringComparison.Ordinal) && int.TryParse(ligne[7..], out int m))
                        minute = m;
                    else if (ligne.StartsWith("Mode=", StringComparison.Ordinal))
                        mode = ligne[5..].Trim();
                }

                ChampHeureArret.Text  = heure.ToString();
                ChampMinuteArret.Text = minute.ToString();
                ChoixTypeArret.SelectedIndex = mode.Equals(ModeVeille, StringComparison.OrdinalIgnoreCase) ? 1 : 0;
                return;
            }

            // Pas de fichier : on reprend l'heure ET le mode de la tâche planifiée,
            // si elle existe. Sans cela, une tâche restée en veille alors que le
            // fichier a disparu s'affichait comme un arrêt (comportement de la
            // version WinForms, perdu lors du portage).
            var horaire = TaskSchedulerHelper.GetShutdownTaskTime();
            string? modeTache = TaskSchedulerHelper.GetShutdownTaskMode();

            if (horaire != null)
            {
                ChampHeureArret.Text  = horaire.Value.hour.ToString();
                ChampMinuteArret.Text = horaire.Value.minute.ToString();
            }
            else
            {
                ChampHeureArret.Text  = "1";
                ChampMinuteArret.Text = "30";
            }

            ChoixTypeArret.SelectedIndex =
                (modeTache != null && modeTache.Equals(ModeVeille, StringComparison.OrdinalIgnoreCase))
                    ? 1
                    : (modeTache != null ? 0 : 1);
        }

        private void EcrireConfigArret(int heure, int minute, string mode)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FichierConfigArret)!);

            File.WriteAllLines(FichierConfigArret, new[]
            {
                $"Hour={heure}",
                $"Minute={minute}",
                $"Mode={mode}"
            });
        }

        private async void SurSauvegarderArret(object sender, RoutedEventArgs e)
        {
            try
            {
                int heure  = Borner(ChampHeureArret.Text,  0, 23, 1);
                int minute = Borner(ChampMinuteArret.Text, 0, 59, 30);
                string mode = ModeArretChoisi();

                EcrireConfigArret(heure, minute, mode);

                CoreLog.Info("On/Off", $"Réglage enregistré : {heure:00}:{minute:00}, "
                                     + $"mode {LibelleModeArret(mode)}");

                AfficherMessageOnOff(LanguageManager.Get("Configuration enregistrée.")
                                     ?? "Configuration enregistrée.");

                // Si la tâche existe déjà, on la recrée à la nouvelle heure.
                if (await Task.Run(TaskSchedulerHelper.ShutdownTaskExists))
                {
                    string resultat = await Task.Run(() =>
                        TaskSchedulerHelper.CreateShutdownTask(heure, minute, mode));

                    JournaliserTacheArret("mise à jour", resultat, heure, minute, mode);
                    AfficherMessageOnOff(resultat);
                }
                else
                {
                    CoreLog.Info("On/Off", "'Tâche MCEMonitor_Shutdown absente : rien à "
                                        + "reprogrammer (automatisation désactivée)");
                }

                await RafraichirTacheArretAsync();
            }
            catch (Exception ex)
            {
                AfficherMessageOnOff("Erreur : " + ex.Message, alerte: true);
            }
        }

        private async void SurAutomatisationArret(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_tacheArretExiste)
                {
                    var reponse = Boite.Show(this, 
                        LanguageManager.Get("Voulez-vous vraiment désactiver l'arrêt programmé ?")
                        ?? "Voulez-vous vraiment désactiver l'arrêt programmé ?",
                        LanguageManager.Get("Confirmation") ?? "Confirmation",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Warning);

                    if (reponse != MessageBoxResult.Yes)
                        return;

                    string resultat = await Task.Run(TaskSchedulerHelper.DeleteShutdownTask);

                    JournaliserTacheArret("suppression", resultat, 0, 0, null);
                    AfficherMessageOnOff(resultat);
                }
                else
                {
                    int heure  = Borner(ChampHeureArret.Text,  0, 23, 1);
                    int minute = Borner(ChampMinuteArret.Text, 0, 59, 30);
                    string mode = ModeArretChoisi();

                    string resultat = await Task.Run(() =>
                        TaskSchedulerHelper.CreateShutdownTask(heure, minute, mode));

                    JournaliserTacheArret("création", resultat, heure, minute, mode);
                    AfficherMessageOnOff(resultat);

                    EcrireConfigArret(heure, minute, mode);

                    CoreLog.Info("On/Off", $"Réglage enregistré : {heure:00}:{minute:00}, "
                                         + $"mode {LibelleModeArret(mode)}");
                }

                await RafraichirTacheArretAsync();
            }
            catch (Exception ex)
            {
                AfficherMessageOnOff("Erreur : " + ex.Message, alerte: true);
            }
        }

        private static string LibelleModeArret(string mode)
            => string.Equals(mode, ModeVeille, StringComparison.OrdinalIgnoreCase)
                ? "veille"
                : "arrêt";

        /// <summary>Échéance réelle de la tâche : cinq minutes avant l'heure demandée.</summary>
        private static (int heure, int minute) EcheanceTacheArret(int heure, int minute)
        {
            int m = minute - 5;
            int h = heure;

            if (m < 0)
            {
                m += 60;
                h -= 1;
                if (h < 0) h += 24;
            }

            return (h, m);
        }

        private static void JournaliserTacheArret(
            string action, string resultat, int heure, int minute, string? mode)
        {
            string details = string.Empty;

            if (mode is not null)
            {
                (int h, int m) = EcheanceTacheArret(heure, minute);
                details = $" (demandé {heure:00}:{minute:00} {LibelleModeArret(mode)}, "
                        + $"échéance {h:00}:{m:00})";
            }

            string message = $"Tâche MCEMonitor_Shutdown : {action}{details}"
                           + $" -> {resultat.Trim()}";

            if (resultat.Contains("ERREUR", StringComparison.OrdinalIgnoreCase))
                CoreLog.Warn("On/Off", message);
            else
                CoreLog.Info("On/Off", message);
        }

        private void AfficherMessageOnOff(string message, bool alerte = false)
        {
            AfficherMessageZone(MessageOnOff, message, alerte);
        }

        // ============================================================
        //  ONGLET NETMONITOR
        // ============================================================

        private readonly DispatcherTimer _minuteurServiceNet = new() { Interval = TimeSpan.FromSeconds(3) };

        private bool _basculeNetEnCours;
        private bool _tacheNetExiste;

        private static string CheminServiceNet => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "MCEMonitor",
            "NetMonitor.Service.exe");

        private static string FichierConfigNet => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "MCEMonitor",
            "NetMonitor.config");

        private static bool ServiceNetEnCours =>
            Process.GetProcessesByName("NetMonitor.Service").Length > 0;

        private static bool InterfaceNetOuverte =>
            Process.GetProcessesByName("NetMonitor.UI").Length > 0;

        private void ChargerNet()
        {
            MetAJourEtatServiceNet();
            MetAJourBoutonAutomatiqueNet();
            ChargerReglagesNet();

            if (!EstEleve())
            {
                AfficherMessageNet((LanguageManager.Get("Ui.NotElevatedService") ?? "Fenêtre non élevée : la gestion du service et des tâches planifiées sera refusée par Windows."), alerte: true);
            }

            _minuteurServiceNet.Tick += (s, e) => MetAJourEtatServiceNet();
            _minuteurServiceNet.Start();

            _ = RafraichirTacheNetAsync();
        }

        private void MetAJourEtatServiceNet()
        {
            if (_basculeNetEnCours)
                return;

            bool actif = ServiceNetEnCours;

            BasculeServiceNet.IsChecked = actif;

            TexteEtatServiceNet.Text = actif
                ? (LanguageManager.Get("Service NetMonitor : actif")  ?? "Service NetMonitor : actif")
                : (LanguageManager.Get("Service NetMonitor : arrêté") ?? "Service NetMonitor : arrêté");
        }

        private async Task RafraichirTacheNetAsync()
        {
            try
            {
                _tacheNetExiste = await Task.Run(TaskSchedulerHelper.NetMonitorTaskExists);
                MetAJourBoutonAutomatiqueNet();
            }
            catch { }
        }

        private void MetAJourBoutonAutomatiqueNet()
        {
            BoutonAutomatiqueNet.Content = _tacheNetExiste
                ? (LanguageManager.Get("Automatique ON")  ?? "Automatique ON")
                : (LanguageManager.Get("Automatique OFF") ?? "Automatique OFF");

            BoutonAutomatiqueNet.Style = (Style)FindResource(
                _tacheNetExiste ? "BoutonSucces" : "BoutonDanger");
        }

        private async void SurBasculeServiceNet(object sender, RoutedEventArgs e)
        {
            if (_basculeNetEnCours)
                return;

            _basculeNetEnCours = true;

            MasquerMessage(MessageNet);

            CoreLog.Info("NetMonitor", "Service : "
                                + (ServiceNetEnCours ? "arrêt demandé" : "démarrage demandé"));

            try
            {
                if (ServiceNetEnCours)
                {
                    if (InterfaceNetOuverte)
                    {
                        BasculeServiceNet.IsChecked = true;
                        AfficherMessageNet("Impossible d'arrêter NetMonitor.Service tant que NetMonitor.UI est ouvert.", alerte: true);
                        return;
                    }

                    foreach (var processus in Process.GetProcessesByName("NetMonitor.Service"))
                        processus.Kill();

                    // Ces modules sont des exécutables ordinaires : Kill ne laisse aucune
                    // chance au service de fermer son handle WinDivert, et le pilote
                    // resterait chargé — de quoi empêcher Call of Duty de démarrer.
                    await DechargerPiloteWinDivertAsync();
                }
                else
                {
                    if (!File.Exists(CheminServiceNet))
                    {
                        BasculeServiceNet.IsChecked = false;
                        AfficherMessageNet("NetMonitor.Service.exe introuvable.", alerte: true);
                        return;
                    }

                    Process.Start(new ProcessStartInfo { FileName = CheminServiceNet, UseShellExecute = true });

                    await Task.Delay(1200);

                    if (!ServiceNetEnCours)
                    {
                        BasculeServiceNet.IsChecked = false;
                        AfficherMessageNet("Le service NetMonitor.Service n'a pas pu démarrer.", alerte: true);
                        return;
                    }

                    DemarrerTray("NetMonitor.Tray.exe");
                }
            }
            catch (Exception ex)
            {
                AfficherMessageNet("Erreur : " + ex.Message, alerte: true);
            }
            finally
            {
                _basculeNetEnCours = false;
            }

            await Task.Delay(700);
            MetAJourEtatServiceNet();

            CoreLog.Info("NetMonitor", "Service : "
                                + (ServiceNetEnCours ? "en cours" : "arrêté"));
        }

        private async void SurAutomatisationNet(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_tacheNetExiste)
                {
                    var reponse = Boite.Show(this, 
                        LanguageManager.Get("Voulez-vous vraiment désactiver l'automatisation NetMonitor ?")
                        ?? "Voulez-vous vraiment désactiver l'automatisation NetMonitor ?",
                        LanguageManager.Get("Confirmation") ?? "Confirmation",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Warning);

                    if (reponse != MessageBoxResult.Yes)
                        return;

                    string resultat = await Task.Run(TaskSchedulerHelper.DeleteNetMonitorTask);
                    // Parité WinForms : la tâche du Tray suit celle du service.
                    await Task.Run(TaskSchedulerHelper.DeleteNetTrayTask);
                    JournaliserTache("NetMonitor", "MCEMonitor_NetMonitorService", "suppression", resultat);
                    AfficherMessageNet(resultat);
                }
                else
                {
                    string resultat = await Task.Run(TaskSchedulerHelper.CreateNetMonitorTask);
                    // Parité WinForms : la tâche du Tray suit celle du service.
                    if (!TaskSchedulerHelper.NetTrayTaskExists())
                        await Task.Run(TaskSchedulerHelper.CreateNetTrayTask);
                    JournaliserTache("NetMonitor", "MCEMonitor_NetMonitorService", "création", resultat);
                    AfficherMessageNet(resultat);
                }

                await RafraichirTacheNetAsync();
            }
            catch (Exception ex)
            {
                AfficherMessageNet("Erreur : " + ex.Message, alerte: true);
            }
        }

        private void AfficherMessageNet(string message, bool alerte = false)
        {
            AfficherMessageZone(MessageNet, message, alerte);
        }

        private async void SurOuvrirNetUI(object sender, RoutedEventArgs e)
        {
            if (!ServiceNetEnCours)
            {
                var reponse = Boite.Show(this, 
                    (LanguageManager.Get("Le service NetMonitor n'est pas en cours d'exécution.")
                     ?? "Le service NetMonitor n'est pas en cours d'exécution.")
                    + "\n\n" +
                    (LanguageManager.Get("Voulez-vous le démarrer maintenant ?")
                     ?? "Voulez-vous le démarrer maintenant ?"),
                    LanguageManager.Get("Service non démarré") ?? "Service non démarré",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);

                if (reponse != MessageBoxResult.Yes)
                    return;

                if (!File.Exists(CheminServiceNet))
                {
                    AfficherMessageNet("NetMonitor.Service.exe introuvable.", alerte: true);
                    return;
                }

                Process.Start(new ProcessStartInfo { FileName = CheminServiceNet, UseShellExecute = true });

                await Task.Delay(1200);
                MetAJourEtatServiceNet();

                // Parité WinForms : le Tray démarre avec le service.
                DemarrerTray("NetMonitor.Tray.exe");
            }

            try
            {
                string cheminUI = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "NetMonitor.UI.exe");

                if (!File.Exists(cheminUI))
                {
                    AfficherMessageNet("NetMonitor.UI.exe est introuvable dans le dossier de MCEMonitor.", alerte: true);
                    return;
                }

                Process.Start(new ProcessStartInfo
                {
                    FileName  = cheminUI,
                    Arguments = $"--from-mcem -lang {LanguageManager.CurrentLanguage ?? "fr-FR"}",
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                AfficherMessageNet("Erreur lors de l'ouverture de NetMonitor.UI : " + ex.Message, alerte: true);
            }
        }

        // ============================================================
        //  Réglages de NetMonitor
        // ============================================================

        private void ChargerReglagesNet()
        {
            var config = LireConfig(FichierConfigNet);

            // Valeurs par défaut : celles du service (NetMonitorSettings), pour qu'une
            // clé absente du fichier n'affiche pas une coche contraire à ce que le
            // service applique réellement.
            CaseNetAutoBlock.IsChecked          = EstVrai(config, "AutoBlock", false);
            CaseNetAutoBlockCritical.IsChecked  = EstVrai(config, "AutoBlockCritical", true);
            CaseNetAutoBlockWarning.IsChecked   = EstVrai(config, "AutoBlockWarning", true);
            CaseNetBlockKnownScanners.IsChecked = EstVrai(config, "BlockKnownScanners", false);
            CaseNetBlockBots.IsChecked          = EstVrai(config, "BlockBots", false);
            CaseNetBlockCrawlers.IsChecked      = EstVrai(config, "BlockCrawlers", true);
        }

        private async void SurEnregistrerReglagesNet(object sender, RoutedEventArgs e)
        {
            try
            {
                // Seules les clés de blocage sont touchées. La fusion laisse intact
                // tout le reste du fichier : patterns de sévérité, réseaux ignorés,
                // listes officielles Microsoft et Google, threat intelligence, GeoIP,
                // date de mise à jour de la blacklist… Un File.WriteAllLines, ici,
                // les effaçait à chaque enregistrement.
                var modifications = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["AutoBlock"]          = TexteBooleen(CaseNetAutoBlock.IsChecked),
                    ["AutoBlockCritical"]  = TexteBooleen(CaseNetAutoBlockCritical.IsChecked),
                    ["AutoBlockWarning"]   = TexteBooleen(CaseNetAutoBlockWarning.IsChecked),
                    ["BlockKnownScanners"] = TexteBooleen(CaseNetBlockKnownScanners.IsChecked),
                    ["BlockBots"]          = TexteBooleen(CaseNetBlockBots.IsChecked),
                    ["BlockCrawlers"]      = TexteBooleen(CaseNetBlockCrawlers.IsChecked)
                };

                FusionnerConfigNet(modifications);

                CoreLog.Info("NetMonitor", "Réglages enregistrés");

                bool recharge = await ServiceReload.RechargerAsync(ServiceReload.PipeNet);

                if (recharge)
                {
                    CoreLog.Info("NetMonitor", "Service rechargé à chaud");
                    AfficherMessageNet(LanguageManager.Get("Réglages enregistrés, service rechargé.")
                                       ?? "Réglages enregistrés, service rechargé.");
                }
                else if (!ServiceNetEnCours)
                {
                    CoreLog.Info("NetMonitor", "Service arrêté : réglages appliqués à son démarrage");
                    AfficherMessageNet(LanguageManager.Get("Réglages enregistrés. Le service n'est pas démarré : ils seront appliqués à son démarrage.")
                                       ?? "Réglages enregistrés. Le service n'est pas démarré : ils seront appliqués à son démarrage.");
                }
                else
                {
                    CoreLog.Warn("NetMonitor", "Service non notifié : redémarrage nécessaire");
                    AfficherMessageNet(LanguageManager.Get("Réglages enregistrés, mais le service n'a pas pu être notifié : redémarrez-le.")
                                       ?? "Réglages enregistrés, mais le service n'a pas pu être notifié : redémarrez-le.");
                }
            }
            catch (Exception ex)
            {
                AfficherMessageNet("Erreur lors de l'enregistrement : " + ex.Message, alerte: true);
            }
        }

        private static string TexteBooleen(bool? valeur) => valeur == true ? "true" : "false";

        /// <summary>
        /// Met à jour quelques clés de NetMonitor.config sans rien perdre du reste.
        ///
        /// Les valeurs sont remplacées sur place, les clés absentes sont ajoutées à
        /// la suite du bloc de blocage automatique, et tout ce qui n'est pas cité —
        /// commentaires, patterns, listes officielles, date de la blacklist — est
        /// recopié tel quel. Réécrire le fichier entier, comme le faisait
        /// l'enregistrement précédent, remettait le service sur ses valeurs par
        /// défaut sans le moindre avertissement.
        /// </summary>
        private void FusionnerConfigNet(Dictionary<string, string> modifications)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FichierConfigNet)!);

            var restants = new Dictionary<string, string>(modifications, StringComparer.OrdinalIgnoreCase);
            var lignes   = new List<string>();

            if (File.Exists(FichierConfigNet))
                lignes.AddRange(File.ReadAllLines(FichierConfigNet));

            int derniereModifiee = -1;

            for (int i = 0; i < lignes.Count; i++)
            {
                string ligne = lignes[i];

                if (string.IsNullOrWhiteSpace(ligne) || ligne.TrimStart().StartsWith("#", StringComparison.Ordinal))
                    continue;

                var parties = ligne.Split('=', 2);
                if (parties.Length != 2)
                    continue;

                string cle = parties[0].Trim();

                if (restants.TryGetValue(cle, out var valeur))
                {
                    lignes[i] = cle + "=" + valeur;
                    restants.Remove(cle);
                    derniereModifiee = i;
                }
            }

            if (restants.Count > 0)
            {
                var manquantes = restants.Select(kv => kv.Key + "=" + kv.Value).ToList();

                if (derniereModifiee >= 0)
                {
                    lignes.InsertRange(derniereModifiee + 1, manquantes);
                }
                else
                {
                    if (lignes.Count > 0 && lignes[^1].Length > 0)
                        lignes.Add(string.Empty);

                    lignes.Add("# --- Blocage automatique ---");
                    lignes.AddRange(manquantes);
                }
            }

            File.WriteAllLines(FichierConfigNet, lignes);
        }

        // Lecture commune des fichiers de configuration « clé=valeur ».
        private static Dictionary<string, string> LireConfig(string chemin)
        {
            var valeurs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            if (!File.Exists(chemin))
                return valeurs;

            foreach (string ligne in File.ReadAllLines(chemin))
            {
                if (string.IsNullOrWhiteSpace(ligne) || ligne.StartsWith("#", StringComparison.Ordinal))
                    continue;

                var parties = ligne.Split('=', 2);
                if (parties.Length != 2)
                    continue;

                valeurs[parties[0].Trim()] = parties[1].Trim();
            }

            return valeurs;
        }

        // ============================================================
        //  ONGLET À PROPOS
        // ============================================================

        private void SurBasculerMajAuto(object sender, RoutedEventArgs e)
        {
            GestionnaireMaj.EnregistrerReceptionAuto(CaseMajAuto.IsChecked == true);
        }

        private async void SurVerifierMaj(object sender, RoutedEventArgs e)
        {
            await VerifierMajAsync(silencieux: false);
        }

        /// <summary>
        /// Interroge GitHub. En mode silencieux — au démarrage — on ne dit rien
        /// quand il n'y a rien de nouveau ; le bouton, lui, confirme qu'on est à jour.
        /// </summary>
        private async Task VerifierMajAsync(bool silencieux, bool forcer = false)
        {
            string actuelle = GestionnaireMaj.VersionAffichable();
            var    maj      = await GestionnaireMaj.ChercherAsync(actuelle, forcer);

            if (maj == null)
            {
                if (!silencieux)
                {
                    Boite.Show(this,
                        string.Format(LanguageManager.Get("Vous êtes à jour : version {0}.")
                                      ?? "Vous êtes à jour : version {0}.", actuelle),
                        LanguageManager.Get("Mises à jour") ?? "Mises à jour",
                        MessageBoxButton.OK, MessageBoxImage.Information);
                }
                return;
            }

            string message;

            if (maj.Version == actuelle)
            {
                // Version forcée : la dernière publiée est celle qui est déjà là.
                message = string.Format(LanguageManager.Get("MCEMonitor {0} est déjà la dernière version publiée. La réinstaller ?")
                                        ?? "MCEMonitor {0} est déjà la dernière version publiée. La réinstaller ?", maj.Version)
                        + "\n\n"
                        + (LanguageManager.Get("Voulez-vous la télécharger et l'installer ?") ?? "Voulez-vous la télécharger et l'installer ?");
            }
            else
            {
                message =
                    string.Format(LanguageManager.Get("Une nouvelle version est disponible : MCEMonitor {0} (vous avez {1}).")
                                  ?? "Une nouvelle version est disponible : MCEMonitor {0} (vous avez {1}).",
                                  maj.Version, actuelle)
                    + "\n\n"
                    + (maj.ApkDisponible
                        ? (LanguageManager.Get("L'APK Android de cette version est aussi disponible.") ?? "L'APK Android de cette version est aussi disponible.") + "\n\n"
                        : "")
                    + (LanguageManager.Get("Voulez-vous la télécharger et l'installer ?") ?? "Voulez-vous la télécharger et l'installer ?");
            }

            var choix = Boite.Show(this, message,
                                   LanguageManager.Get("Mises à jour") ?? "Mises à jour",
                                   MessageBoxButton.YesNo, MessageBoxImage.Question);

            if (choix != MessageBoxResult.Yes)
                return;

            string dossier = Path.Combine(Path.GetTempPath(), "MCEMonitor");
            Directory.CreateDirectory(dossier);
            string installeur = Path.Combine(dossier, $"MCEMonitorSetup-{maj.Version}.0.exe");

            const string explicationModele = "Le paquet d'installation de MCEMonitor {0} va être téléchargé. L'installeur prendra ensuite le relais : les services seront arrêtés le temps de la copie, et MCEMonitor se fermera pour libérer ses fichiers. Les services à relancer le seront depuis MCEMonitor, après l'installation.";

            string explication = string.Format(
                LanguageManager.Get(explicationModele) ?? explicationModele,
                maj.Version);

            var fenetre = new FenetreTelechargement(
                string.Format(LanguageManager.Get("Téléchargement de MCEMonitor {0}")
                              ?? "Téléchargement de MCEMonitor {0}", maj.Version),
                (progression, annulation) =>
                    GestionnaireMaj.TelechargerAsync(maj.InstalleurUrl, installeur, progression, annulation),
                explication,
                LanguageManager.Get("Téléchargement terminé.") ?? "Téléchargement terminé.",
                LanguageManager.Get("Installer") ?? "Installer",
                LanguageManager.Get("Téléchargement…") ?? "Téléchargement…");

            fenetre.Owner = this;
            fenetre.ShowDialog();

            // Rien n'est lancé sans un clic sur « Installer » : fermer la fenêtre
            // autrement laisse la mise à jour en attente.
            if (!fenetre.Reussi || !fenetre.BoutonFinalClique)
                return;

            // L'installeur s'ouvre avec son assistant visible : l'utilisateur voit ce
            // qu'il fait, et la dernière page propose de relancer MCEMonitor (case
            // cochée par défaut). L'interface se ferme pour libérer ses fichiers.
            Process.Start(new ProcessStartInfo(installeur)
            {
                UseShellExecute = true
            });

            Application.Current.Shutdown();
        }

        private void ChargerAbout()
        {
            // Même source que la version WinForms : la version dite « display »,
            // c'est-à-dire l'InformationalVersion amputée du suffixe de build GitVersion.
            var assembly = Assembly.GetExecutingAssembly();

            string versionComplete = assembly
                .GetCustomAttributes(typeof(AssemblyInformationalVersionAttribute), false)
                .OfType<AssemblyInformationalVersionAttribute>()
                .FirstOrDefault()?.InformationalVersion ?? "Inconnue";

            // GitVersion produit « 3.5.1+Branch.main.Sha.77a56de » : on garde le numéro
            // de version, et le commit entre parenthèses.
            //
            // Le commit est indispensable depuis que les séries sont taguées : sans
            // commits après le tag, GitVersion n ajoute plus de quatrième nombre, et
            // deux binaires différents annoncent tous deux « 3.5.1 ».
            string versionAffichable = versionComplete.Split('+')[0].Split('-')[0];
            string commit = CommitCourt(versionComplete);

            TexteVersion.Text = commit.Length > 0
                ? $"Version {versionAffichable} ({commit})"
                : "Version " + versionAffichable;

            TexteLicence.Text = LicenceMit;
        }

        /// <summary>
        /// Sept premiers caractères du commit, extraits de l InformationalVersion
        /// (« …Sha.77a56de »). Chaîne vide si l information n y figure pas.
        /// </summary>
        private static string CommitCourt(string versionComplete)
        {
            int marque = versionComplete.IndexOf("Sha.", StringComparison.OrdinalIgnoreCase);
            if (marque < 0) return "";

            string reste = versionComplete.Substring(marque + 4).Trim();

            var propre = new System.Text.StringBuilder();
            foreach (char c in reste)
            {
                if (!Uri.IsHexDigit(c)) break;
                propre.Append(c);
            }

            string hash = propre.ToString();
            return hash.Length > 7 ? hash.Substring(0, 7) : hash;
        }

        private static string DossierLogs => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "MCEMonitor",
            "Logs");

        private void SurOuvrirLogs(object sender, RoutedEventArgs e)
        {
            try
            {
                Directory.CreateDirectory(DossierLogs);
                Process.Start("explorer.exe", DossierLogs);
            }
            catch (Exception ex)
            {
                Boite.Show(this, 
                    (LanguageManager.Get("Impossible d'ouvrir le dossier Logs.")
                     ?? "Impossible d'ouvrir le dossier Logs.") + "\n\n" + ex.Message,
                    LanguageManager.Get("Erreur") ?? "Erreur",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        private void SurPurgerLogs(object sender, RoutedEventArgs e)
        {
            try
            {
                if (Directory.Exists(DossierLogs))
                {
                    foreach (string fichier in Directory.GetFiles(DossierLogs))
                        File.Delete(fichier);
                }
                else
                {
                    Directory.CreateDirectory(DossierLogs);
                }

                Boite.Show(this, 
                    LanguageManager.Get("Tous les logs ont été purgés.") ?? "Tous les logs ont été purgés.",
                    LanguageManager.Get("Succès") ?? "Succès",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                Boite.Show(this, 
                    (LanguageManager.Get("Erreur lors de la purge des logs.")
                     ?? "Erreur lors de la purge des logs.") + "\n\n" + ex.Message,
                    LanguageManager.Get("Erreur") ?? "Erreur",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        // Le choix est enregistré, puis appliqué au démarrage suivant : les styles
        // référencent les couleurs en StaticResource, résolu une seule fois au
        // chargement.
        private void SurChoisirTheme(object sender, RoutedEventArgs e)
        {
            bool estClair = GestionnaireTheme.ThemeChoisi() == GestionnaireTheme.Clair;

            string etat = estClair
                ? (LanguageManager.Get("Le thème clair est actif.") ?? "Le thème clair est actif.")
                : (LanguageManager.Get("Le thème sombre est actif.") ?? "Le thème sombre est actif.");

            string question = estClair
                ? (LanguageManager.Get("Passer au thème sombre ?") ?? "Passer au thème sombre ?")
                : (LanguageManager.Get("Passer au thème clair ?") ?? "Passer au thème clair ?");

            var reponse = Boite.Show(this,
                etat + "\n\n" + question,
                LanguageManager.Get("Changer de thème") ?? "Changer de thème",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (reponse != MessageBoxResult.Yes)
                return;

            bool ok = GestionnaireTheme.Enregistrer(
                estClair ? GestionnaireTheme.Sombre : GestionnaireTheme.Clair);

            if (!ok)
            {
                Boite.Show(this,
                    LanguageManager.Get("Impossible d'enregistrer le choix du thème.")
                        ?? "Impossible d'enregistrer le choix du thème.",
                    LanguageManager.Get("Changer de thème") ?? "Changer de thème",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            // Le thème est lu au démarrage : on propose de relancer tout de suite, en
            // précisant que les interfaces déjà ouvertes garderont l'ancien thème.
            var redemarrer = Boite.Show(this,
                (LanguageManager.Get("Le thème sera appliqué au prochain démarrage de MCEMonitor.")
                    ?? "Le thème sera appliqué au prochain démarrage de MCEMonitor.")
                + "\n\n"
                + (LanguageManager.Get("Les interfaces de modules déjà ouvertes conserveront l'ancien thème jusqu'à leur fermeture.")
                    ?? "Les interfaces de modules déjà ouvertes conserveront l'ancien thème jusqu'à leur fermeture.")
                + "\n\n"
                + (LanguageManager.Get("Redémarrer MCEMonitor maintenant ?")
                    ?? "Redémarrer MCEMonitor maintenant ?"),
                LanguageManager.Get("Changer de thème") ?? "Changer de thème",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (redemarrer == MessageBoxResult.Yes)
                Redemarrer();
        }

        /// <summary>
        /// Relance l'application et ferme l'instance courante.
        /// </summary>
        private static void Redemarrer()
        {
            try
            {
                string? executable = Environment.ProcessPath;

                if (string.IsNullOrEmpty(executable))
                {
                    Boite.Show(null!,
                        LanguageManager.Get("Redémarrage impossible : exécutable introuvable.")
                            ?? "Redémarrage impossible : exécutable introuvable.",
                        LanguageManager.Get("Changer de thème") ?? "Changer de thème",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    return;
                }

                // Le mutex doit être rendu avant que le successeur ne démarre.
                App.LibererInstanceUnique();

                Process.Start(new ProcessStartInfo
                {
                    FileName        = executable,
                    UseShellExecute = true
                });

                Application.Current.Shutdown();
            }
            catch (Exception ex)
            {
                Boite.Show(null!,
                    (LanguageManager.Get("Redémarrage impossible : ") ?? "Redémarrage impossible : ") + ex.Message,
                    LanguageManager.Get("Erreur") ?? "Erreur",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        private const string LicenceMit = """
            Permission is hereby granted, free of charge, to any person obtaining a copy
            of this software and associated documentation files (the "Software"), to deal
            in the Software without restriction, including without limitation the rights
            to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
            copies of the Software, and to permit persons to whom the Software is
            furnished to do so, subject to the following conditions:

            The above copyright notice and this permission notice shall be included in all
            copies or substantial portions of the Software.

            THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
            IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
            FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
            AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
            LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
            OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
            SOFTWARE.
            """;
    }
}
