using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using MCEMonitor.Languages;
using System.Text;
using System.ComponentModel;
using System.Windows.Data;
using System.Collections.Specialized;
using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace NetMonitor.UI
{
    public partial class MainWindow : Window
    {
        // Adresses des listes officielles. Elles ne sont pas saisies dans l'onglet :
        // une fenêtre les édite, et elles sont reportées dans le fichier de
        // configuration au moment de l'enregistrement.
        private string _urlMicrosoft   = "";
        private string _urlGoogleCommon  = "https://developers.google.com/crawling/ipranges/common-crawlers.json";
        private string _urlGoogleSpecial = "https://developers.google.com/crawling/ipranges/special-crawlers.json";
        private string _urlGoogleUser    = "https://developers.google.com/crawling/ipranges/user-triggered-fetchers.json";
        private string _urlAws         = "https://ip-ranges.amazonaws.com/ip-ranges.json";
        /// <summary>
        /// Plage autorisée du serveur web de NetMonitor. Chaque module de la suite
        /// occupe la sienne : la passerelle HTTPS les retrouve en balayant ces plages.
        /// </summary>
        private const int PortWebMin = 14000;
        private const int PortWebMax = 14050;

        // ============================================================
        //  Barre de titre personnalisée (WindowStyle=None + WindowChrome)
        //  La barre Windows est supprimée ; Réduire / Agrandir / Fermer sont
        //  recréés dans l'en-tête de la fenêtre.
        // ============================================================

        [DllImport("dwmapi.dll", PreserveSig = true)]
        private static extern int DwmSetWindowAttribute(IntPtr fenetre, int attribut, ref int valeur, int taille);

        private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;   // Windows 11
        private const int DWMWCP_ROUND                   = 2;

        // ------------------------------------------------------------
        //  Agrandissement borne a la zone de travail
        //  Sans WindowStyle, Windows agrandit la fenetre sur le moniteur
        //  entier : elle recouvre la barre des taches et son bas devient
        //  inaccessible. WM_GETMINMAXINFO permet d'imposer la zone de
        //  travail du moniteur qui contient la fenetre.
        // ------------------------------------------------------------

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X; public int Y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left; public int Top; public int Right; public int Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MINMAXINFO
        {
            public POINT ptReserved;
            public POINT ptMaxSize;
            public POINT ptMaxPosition;
            public POINT ptMinTrackSize;
            public POINT ptMaxTrackSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MONITORINFO
        {
            public int  cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public int  dwFlags;
        }

        private const int WM_GETMINMAXINFO        = 0x0024;
        private const int MONITOR_DEFAULTTONEAREST = 2;

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr fenetre, int drapeau);

        [DllImport("user32.dll")]
        private static extern bool GetMonitorInfo(IntPtr moniteur, ref MONITORINFO info);

        /// <summary>
        /// Coins arrondis : WindowChrome.CornerRadius est sans effet sous Windows 11,
        /// il faut le demander à DWM. Sous Windows 10 l'attribut est inconnu, l'appel
        /// est sans effet et les angles restent carrés.
        /// </summary>
        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);

            IntPtr handle = new WindowInteropHelper(this).Handle;

            try
            {
                int arrondi = DWMWCP_ROUND;
                DwmSetWindowAttribute(handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref arrondi, sizeof(int));
            }
            catch
            {
                // Windows 10 : rien à faire, la fenêtre reste à angles droits.
            }

            // L'agrandissement doit s'arrêter à la zone de travail.
            try { HwndSource.FromHwnd(handle)?.AddHook(Fenetre_WndProc); }
            catch { /* sans hook, la fenêtre s'agrandit sur le moniteur entier */ }
        }

        /// <summary>
        /// Borne la fenêtre agrandie à la zone de travail du moniteur courant, pour
        /// qu'elle ne passe pas sous la barre des tâches.
        /// </summary>
        private IntPtr Fenetre_WndProc(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool traite)
        {
            if (message != WM_GETMINMAXINFO) return IntPtr.Zero;

            IntPtr moniteur = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
            if (moniteur == IntPtr.Zero) return IntPtr.Zero;

            var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (!GetMonitorInfo(moniteur, ref info)) return IntPtr.Zero;

            var mmi = Marshal.PtrToStructure<MINMAXINFO>(lParam);

            RECT ecran = info.rcMonitor;
            RECT zone  = info.rcWork;

            mmi.ptMaxPosition.X = zone.Left - ecran.Left;
            mmi.ptMaxPosition.Y = zone.Top  - ecran.Top;
            mmi.ptMaxSize.X     = zone.Right  - zone.Left;
            mmi.ptMaxSize.Y     = zone.Bottom - zone.Top;

            Marshal.StructureToPtr(mmi, lParam, true);
            traite = true;
            return IntPtr.Zero;
        }

        /// <summary>
        /// L'en-tête fait office de barre de titre : un clic déplace la fenêtre,
        /// un double-clic bascule agrandi / normal.
        /// Les contrôles de l'en-tête (boutons) gèrent leurs propres clics et
        /// n'atteignent donc jamais ce gestionnaire.
        /// </summary>
        private void HeaderBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2)
            {
                ToggleWindowState();
                return;
            }

            if (e.ButtonState == MouseButtonState.Pressed)
            {
                try { DragMove(); }
                catch (InvalidOperationException) { /* bouton relâché avant le déplacement */ }
            }
        }

        private void ToggleWindowState()
        {
            WindowState = WindowState == WindowState.Maximized
                ? WindowState.Normal
                : WindowState.Maximized;
        }

        private void TitleBarMinimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

        private void TitleBarMaximize_Click(object sender, RoutedEventArgs e) => ToggleWindowState();

        private void TitleBarClose_Click(object sender, RoutedEventArgs e) => Close();

        // ============================================================

        // Limite d'affichage par défaut des tableaux
        private const int DisplayLimit = 12;

        private readonly ObservableCollection<GroupedAlertRow>      _activeIntrusions           = new();
        private readonly ObservableCollection<BlockedIpRow>         _blockedIps                 = new();
        private readonly ObservableCollection<AlertRow>             _alertsHistory              = new();
        private readonly ObservableCollection<ConnectionRow>        _connections                = new();
        private readonly ObservableCollection<AuditGroupedRow>      _auditGrouped               = new();
        private readonly ObservableCollection<PendingProcessRow>    _pendingProcesses           = new();
        private List<PendingProcessRow>                             _allPendingProcesses        = new();
        private bool                                                _showAllPending             = false;        
        
        // --- Stats ---
        private readonly ObservableCollection<StatsCountryRow>      _statsActiveCountries      = new();
        private readonly ObservableCollection<StatsDetectorRow>     _statsActiveDetectors      = new();
        private readonly ObservableCollection<StatsCountryRow>      _statsBlockedCountries     = new();
        private readonly ObservableCollection<StatsDetectorRow>     _statsBlockedDetectors     = new();
        private readonly ObservableCollection<BlockedIpRetryRow>    _blockedRetries            = new();
        private readonly ObservableCollection<WhitelistEntryRow>    _whitelistEntries          = new();
        private readonly ObservableCollection<TrustedDeviceRow>     _trustedDevices            = new();        
        private readonly ObservableCollection<StatsProcessRow>      _statsTopProcesses         = new();
        private readonly ObservableCollection<StatsBucketRow>       _statsActivityBuckets      = new();
        private GlobalStatsDto?                                     _lastStats;
        private TimeGranularity                                     _currentGranularity        = TimeGranularity.Hour;        
        private readonly ObservableCollection<StatsSeverityRow>     _statsSeverityDistribution = new();
        private readonly ObservableCollection<StatsIspRow>          _statsActiveIsps           = new();
        private readonly ObservableCollection<StatsIspRow>          _statsBlockedIsps          = new();        

        // Données complètes (pour le dépliage Voir plus)
        private List<GroupedAlertRow>       _allActiveGrouped       = new();
        private List<BlockedIpRow>          _allBlockedIps          = new();
        private List<AlertRow>              _allAlertsHistory       = new();
        private List<AuditGroupedRow>       _allAuditGrouped        = new();

        // Flags "Voir plus" par tableau
        private bool                        _showAllActive          = false;
        private bool                        _showAllBlocked         = false;
        private bool                        _showAllHistory         = false;
        private bool                        _showAllAudit           = false;

        private readonly DispatcherTimer    _refreshTimer           = null!;
        private bool                        _isRefreshing           = false;

        /// <summary>
        /// Vert commun aux trois pastilles de la barre d'état — service, GeoIP et
        /// pilote. Une seule définition, pour qu'elles ne divergent plus.
        /// </summary>
        private static readonly SolidColorBrush VertStatut =
            new SolidColorBrush(Color.FromRgb(0x6C, 0xCB, 0x5F));

        /// <summary>
        /// Ambre des alertes, déjà employé par les titres d'avertissement de
        /// l'interface : la pastille d'un conflit de pilote prend la même teinte.
        /// </summary>
        private static readonly SolidColorBrush OrangeAlerte =
            new SolidColorBrush(Color.FromRgb(0xFF, 0xB9, 0x00));
        private DateTime                    _lastConfigWriteTime    = DateTime.MinValue;
        private long                        _lastConfigSize         = -1;
        private bool                        _loadingWebConfig       = false;
        private bool                        _loadingOtpConfig       = false;

        // ⚠ hash pour éviter la reconstruction des intrusions actives
        private string? _lastActiveHash;
        
        // ⚠ offset du scroll global (ScrollViewer de l'onglet actif)
        private double _lastGlobalScroll = 0;
        
        // Délai pendant lequel on tolère une sélection sans rafraîchir l'UI.
        // Au-delà, on force le refresh : les mécanismes de préservation
        // (RestoreBlockedSelection, RestoreAlertSelection, RefreshPreservingSelection…)
        // restaureront la sélection. Cela évite que l'UI se fige indéfiniment
        // si l'utilisateur laisse une ligne sélectionnée en s'absentant.
        private static readonly TimeSpan SelectionGracePeriod = TimeSpan.FromMinutes(2);
        private DateTime? _selectionSince; 

        // Vrai dès que l'utilisateur filtre, cherche ou trie : la minuterie se tait
        // et le bandeau de la barre d'état le signale. Les boutons d'actualisation
        // la relancent.
        private bool _autoRefreshSuspendu;

        private void SuspendreAutoRefresh()
        {
            if (_autoRefreshSuspendu) return;

            _autoRefreshSuspendu = true;
            BandeauAutoRefresh.Visibility = Visibility.Visible;
        }

        private void ReprendreAutoRefresh()
        {
            _autoRefreshSuspendu = false;
            BandeauAutoRefresh.Visibility = Visibility.Collapsed;
        }

        private async void ReprendreAutoRefresh_Click(object sender, RoutedEventArgs e)
        {
            ReprendreAutoRefresh();
            await RefreshSafe();
        }
               
        // Problèmes déjà notifiés à l'utilisateur (clé = Category + Message)
        // Utilise un dictionnaire avec timestamp pour permettre la re-notification
        // après un délai (permet de re-signaler un problème qui réapparaît après
        // résolution, tout en bornant la croissance mémoire).
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTime> _notifiedProblems = new();

        // Délai avant de re-notifier un même problème (permet à l'utilisateur
        // d'être re-alerté si le problème réapparaît plus tard, après avoir
        // été résolu entre-temps).
        private static readonly TimeSpan ProblemNotificationTtl = TimeSpan.FromHours(24);

        // Limite de sécurité : si la HashSet dépasse cette taille (théoriquement
        // impossible vu la TTL, mais ceinture + bretelles), on purge les entrées
        // les plus anciennes.
        private const int MaxNotifiedProblems = 200;   

        public MainWindow()
        {
            InitializeComponent();

            SurveillerReglages();

            string[] args = Environment.GetCommandLineArgs();
            if (args.Length < 2 || args[1] != "--from-mcem")
            {
                Boite.Show(this, 
                    LanguageManager.Get("NetMonitor.UI ne peut être lancé que depuis MCEMonitor.") ?? "NetMonitor.UI ne peut être lancé que depuis MCEMonitor.",
                    LanguageManager.Get("Accès refusé") ?? "Accès refusé", MessageBoxButton.OK, MessageBoxImage.Error);
                Application.Current.Shutdown();
                return;
            }

            bool serviceRunning = Process.GetProcessesByName("NetMonitor.Service").Length > 0;
            if (!serviceRunning)
            {
                Boite.Show(this, 
                    (LanguageManager.Get("Le service NetMonitor n'est pas démarré.\n") ?? "Le service NetMonitor n'est pas démarré.\n") +
                    LanguageManager.Get("Veuillez lancer MCEMonitor pour le démarrer automatiquement.") ?? "Veuillez lancer MCEMonitor pour le démarrer automatiquement.",
                    LanguageManager.Get("Service non démarré") ?? "Service non démarré", MessageBoxButton.OK, MessageBoxImage.Warning);
                Close();
                return;
            }

            ActiveIntrusionsGrid.ItemsSource            = _activeIntrusions;
            BlockedIpsGrid.ItemsSource                  = _blockedIps;
            AlertsHistoryGrid.ItemsSource               = _alertsHistory;
            ConnectionsGrid.ItemsSource                 = _connections;
            AuditGrid.ItemsSource                       = _auditGrouped;
            PendingProcessesGrid.ItemsSource            = _pendingProcesses;
            PendingProcessesGrid.PreviewMouseWheel      += DataGrid_PreviewMouseWheel;

            // Stats — section 1 (Active / 24h selon mode)
            StatsActiveIspsGrid.ItemsSource             = _statsActiveIsps;
            StatsActiveCountriesGrid.ItemsSource        = _statsActiveCountries;
            StatsActiveDetectorsGrid.ItemsSource        = _statsActiveDetectors;

            // Stats — section 2 (bloquées depuis le début)
            StatsBlockedIspsGrid.ItemsSource            = _statsBlockedIsps;
            StatsBlockedCountriesGrid.ItemsSource       = _statsBlockedCountries;
            StatsBlockedDetectorsGrid.ItemsSource       = _statsBlockedDetectors;

            // Stats — graphiques et analyses
            StatsTopProcessesGrid.ItemsSource           = _statsTopProcesses;
            StatsSeverityDistributionGrid.ItemsSource   = _statsSeverityDistribution;

            // Stats — activité multi-granularités
            StatsActivityGrid.ItemsSource               = _statsActivityBuckets;           

            // Scroll global sur les onglets
            ActiveIntrusionsGrid.PreviewMouseWheel     += DataGrid_PreviewMouseWheel;
            BlockedIpsGrid.PreviewMouseWheel           += DataGrid_PreviewMouseWheel;
            AlertsHistoryGrid.PreviewMouseWheel        += DataGrid_PreviewMouseWheel;
            AuditGrid.PreviewMouseWheel                += DataGrid_PreviewMouseWheel;

            // Interceptions
            BlockedRetriesGrid.ItemsSource              = _blockedRetries;

            WireAllGridSorting();
            WireAllGridDoubleClick();
            WireAllGridDeselect();
            InitializeAllFilters();
            WhitelistGrid.ItemsSource                   = _whitelistEntries;
            TrustedDevicesGrid.ItemsSource              = _trustedDevices;            
            
            _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            _refreshTimer.Tick += async (_, __) =>
            {
                // ────────────────────────────────────────────────────────
                //  Suspendue dès que l'utilisateur touche à un filtre, à une
                //  recherche ou à un tri : le rechargement ramènerait la vue au
                //  point zéro au moment précis où il est en train de la lire.
                //  Les boutons d'actualisation la relancent.
                // ────────────────────────────────────────────────────────
                if (_autoRefreshSuspendu)
                    return;

                // ────────────────────────────────────────────────────────
                //  Anti-freeze : tolère une sélection pendant 2 min maximum.
                //  Au-delà, force le refresh (les sélections seront restaurées
                //  par les helpers Restore*). Évite que l'UI ne se fige
                //  indéfiniment si l'utilisateur laisse une ligne sélectionnée.
                // ────────────────────────────────────────────────────────
                if (HasActiveSelection())
                {
                    _selectionSince ??= DateTime.UtcNow;

                    if ((DateTime.UtcNow - _selectionSince.Value) < SelectionGracePeriod)
                        return;   // encore dans la période de grâce → skip
                }
                else
                {
                    _selectionSince = null;
                }

                await RefreshSafe();
            };
            _refreshTimer.Start();

            _ = InitializeAsync();
            
            // Écoute le changement de granularité depuis le panneau des graphiques
            ChartsPanel.GranularityChanged += (g) =>
            {
                _currentGranularity = g;
                ApplyGranularity();
            };            
        }

        // ------------------------------------------------------------
        //  Refresh principal
        // ------------------------------------------------------------
        // ------------------------------------------------------------
        //  Indicateur GeoIP
        // ------------------------------------------------------------

        /// <summary>
        /// Pastille de la barre d'état : verte quand les résolutions passent, rouge
        /// quand le quota de l'API est épuisé, grise quand la géolocalisation est
        /// désactivée. L'infobulle donne la reprise ou le nombre d'IP en cache.
        /// </summary>
        // ------------------------------------------------------------
        //  Indicateur WinDivert
        // ------------------------------------------------------------

        /// <summary>
        /// Pastille du pilote de capture, à la suite de celle de GeoIP : verte quand
        /// la capture tourne, grise quand elle est désactivée, orange pendant un
        /// conflit avec un anti-cheat.
        /// </summary>
        private void RafraichirIndicateurWinDivert(NetStatus status)
        {
            switch (status.winDivert)
            {
                case "actif":
                    WinDivertDot.Fill = VertStatut;
                    WinDivertText.ToolTip = LanguageManager.Get("Capture par pilote active") ?? "Capture par pilote active";
                    break;

                case "conflit":
                    WinDivertDot.Fill = OrangeAlerte;
                    WinDivertText.ToolTip =
                        (LanguageManager.Get("Capture suspendue — conflit avec") ?? "Capture suspendue — conflit avec")
                        + " " + status.winDivertConflit;
                    break;

                case "desactive":
                    WinDivertDot.Fill = Brushes.Gray;
                    WinDivertText.ToolTip = LanguageManager.Get("Pilote de capture désactivé") ?? "Pilote de capture désactivé";
                    break;

                default:
                    WinDivertDot.Fill = Brushes.Gray;
                    WinDivertText.ToolTip = LanguageManager.Get("État du pilote de capture") ?? "État du pilote de capture";
                    break;
            }
        }

        private async Task RafraichirGeoIpAsync()
        {
            var statut = await NetMonitorIpcClient.GetGeoIpStatusAsync();

            if (statut == null)
            {
                GeoIpDot.Fill = Brushes.Gray;
                GeoIpText.ToolTip = LanguageManager.Get("État de la géolocalisation indisponible")
                                    ?? "État de la géolocalisation indisponible";
                return;
            }

            if (!statut.enabled)
            {
                GeoIpDot.Fill = Brushes.Gray;
                GeoIpText.ToolTip = LanguageManager.Get("Géolocalisation désactivée") ?? "Géolocalisation désactivée";
                return;
            }

            if (statut.quota)
            {
                GeoIpDot.Fill = Brushes.OrangeRed;
                GeoIpText.ToolTip =
                    (LanguageManager.Get("Quota épuisé — reprise") ?? "Quota épuisé — reprise") +
                    $" {statut.resumeAt.ToLocalTime():dd/MM HH:mm}" + Environment.NewLine +
                    string.Format(LanguageManager.Get("{0} IP en cache") ?? "{0} IP en cache", statut.cached);
                return;
            }

            GeoIpDot.Fill = VertStatut;
            GeoIpText.ToolTip = string.Format(LanguageManager.Get("Résolutions actives — {0} IP en cache")
                                              ?? "Résolutions actives — {0} IP en cache", statut.cached);
        }

        private async Task RefreshSafe()
        {
            if (_isRefreshing) return;
            _isRefreshing = true;

            try
            {
                CheckConfigFileChanged();

                _lastGlobalScroll = GetActiveTabScrollOffset();

                double activeOffset  = GetScrollOffset(ActiveIntrusionsGrid);
                double blockedOffset = GetScrollOffset(BlockedIpsGrid);
                double historyOffset = GetScrollOffset(AlertsHistoryGrid);
                double auditOffset   = GetScrollOffset(AuditGrid);
                double connsOffset   = GetScrollOffset(ConnectionsGrid);

                // Statut
                var status = await NetMonitorIpcClient.GetStatus();

                if (status == null)
                {
                    StatusText.Text = LanguageManager.Get("Service NetMonitor non joignable") ?? "Service NetMonitor non joignable";
                    StatusDot.Fill = new SolidColorBrush(Colors.OrangeRed);
                }
                else
                {
                    StatusDot.Fill = status.running
                        ? VertStatut
                        : new SolidColorBrush(Colors.Orange);

                    StatusText.Text = status.running
                        ? $"Surveillance active  |  {_activeIntrusions.Count} active(s)  |  {_blockedIps.Count} bloquée(s)"
                        : "Surveillance arrêtée";

                    RafraichirIndicateurWinDivert(status);
                }

                // ---- Problèmes persistants signalés par le service ----
                await CheckPersistentProblemsAsync();

                // ---- Tableau 1 : intrusions actives (groupées par IP) ----
                var active = await NetMonitorIpcClient.GetActiveIntrusions();
                if (active != null)
                {
                    var newHash = string.Join("|", active.Select(a => $"{a.remoteIp}:{a.timestamp:O}"));
                    if (newHash != _lastActiveHash)
                    {
                        _lastActiveHash = newHash;

                        string? selectedIp = (ActiveIntrusionsGrid.SelectedItem as GroupedAlertRow)?.RemoteIp;

                        var grouped = active
                            .Where(a => !string.IsNullOrWhiteSpace(a.remoteIp))
                            .GroupBy(a => a.remoteIp!)
                            .Select(g =>
                            {
                                var mostSevere = g.OrderByDescending(x => SeverityRank(x.severity)).First();
                                var mostRecent = g.OrderByDescending(x => x.timestamp).First();

                                return new GroupedAlertRow
                                {
                                    IsOutbound          = mostRecent.isOutbound,                                
                                    RemoteIp            = g.Key,
                                    FirstSeen           = g.Min(x => x.timestamp),
                                    LastSeen            = g.Max(x => x.timestamp),
                                    Severity            = mostSevere.severity ?? "Info",
                                    Detectors           = string.Join(", ", g.Select(x => x.source).Distinct().OrderBy(x => x)),
                                    Message             = mostRecent.message ?? "",
                                    Count               = g.Count(),
                                    RemotePortsDisplay  = string.Join(", ",
                                        g.Select(x => x.remotePort)
                                         .Where(p => p > 0)
                                         .Distinct()
                                         .OrderBy(p => p)
                                         .Take(5))
                                        is { Length: > 0 } s ? s : "-",
                                    Pid                 = mostRecent.pid,
                                    ProcessName         = mostRecent.processName,
                                    ProcessPath         = mostRecent.processPath,
                                    TrustReason         = mostRecent.trustReason,
                                    Details             = mostRecent.details,
                                    IsKnownScanner      = mostRecent.isKnownScanner,
                                    Country             = mostRecent.country,        
                                    CountryCode         = mostRecent.countryCode,    
                                    Isp                 = mostRecent.isp,            
                                    Org                 = mostRecent.org,            
                                    ReverseDns          = mostRecent.reverseDns,
                                    Origin              = mostRecent.origin ?? "Unknown",
                                    Voie                = mostRecent.voie ?? "",
                                    Voies               = mostRecent.voies ?? new List<string>(),
                                    IpsumNiveau         = mostRecent.ipsumNiveau
                                };
                            })
                            .OrderByDescending(x => SeverityRank(x.Severity))
                            .ThenByDescending(x => x.Count)
                            .ThenByDescending(x => x.LastSeen)
                            .ToList();

                        // Événements sans IP
                        foreach (var a in active.Where(x => string.IsNullOrWhiteSpace(x.remoteIp))
                                                .OrderByDescending(x => x.timestamp).Take(20))
                        {
                            grouped.Add(new GroupedAlertRow
                            {
                                RemoteIp            = null,
                                FirstSeen           = a.timestamp,
                                LastSeen            = a.timestamp,
                                Severity            = a.severity ?? "Info",
                                Detectors           = a.source ?? "",
                                Message             = a.message ?? "",
                                Count               = 1,
                                RemotePortsDisplay  = a.remotePort > 0 ? a.remotePort.ToString() : "-",
                                Pid                 = a.pid,
                                ProcessName         = a.processName,
                                ProcessPath         = a.processPath,
                                TrustReason         = a.trustReason,
                                Details             = a.details,
                                IsKnownScanner      = a.isKnownScanner,
                                Country             = a.country,        
                                CountryCode         = a.countryCode,    
                                Isp                 = a.isp,            
                                Org                 = a.org,            
                                ReverseDns          = a.reverseDns,
                                Origin              = a.origin ?? "Unknown"                                      
                            });
                        }

                        _allActiveGrouped = grouped;
                        ApplyDisplayLimit(_activeIntrusions, _allActiveGrouped, _showAllActive);
                        UpdateMoreIndicator(panelActiveMore, txtActiveMoreLabel, _allActiveGrouped.Count, _showAllActive);
                        if (!_showAllActive)
                            ActiveIntrusionsGrid.Height = CalculateDataGridHeight(_activeIntrusions.Count);

                        if (!string.IsNullOrEmpty(selectedIp))
                        {
                            foreach (var item in _activeIntrusions)
                            {
                                if (item.RemoteIp == selectedIp)
                                {
                                    ActiveIntrusionsGrid.SelectedItem = item;
                                    break;
                                }
                            }
                        }
                    }
                }

                // ---- Tableau 1bis : processus en attente d'examen ----
                var pending = await NetMonitorIpcClient.GetPendingProcesses();
                if (pending != null)
                {
                    // ✅ Utilise le helper générique déjà présent dans ta classe
                    RefreshPreservingSelection<PendingProcessRow>(
                        PendingProcessesGrid,
                        row => row.ProcessPath,               // clé unique : chemin complet
                        () =>
                        {
                            _allPendingProcesses = pending
                                .OrderByDescending(x => SeverityRank(x.severity))
                                .ThenByDescending(x => x.count)
                                .ThenByDescending(x => x.lastSeen)
                                .Select(p => new PendingProcessRow
                                {
                                    IsOutbound  = false,
                                    ProcessPath = p.processPath,
                                    ProcessName = p.processName,
                                    TrustReason = p.trustReason,
                                    RemoteIp    = p.remoteIp,
                                    RemotePort  = p.remotePort,
                                    Pid         = p.pid,
                                    FirstSeen   = p.firstSeen,
                                    LastSeen    = p.lastSeen,
                                    Count       = p.count,
                                    Severity    = p.severity,
                                    Detector    = p.detector,
                                    Origin      = p.origin ?? "Unknown"
                                })
                                .ToList();

                            ApplyDisplayLimit(_pendingProcesses, _allPendingProcesses, _showAllPending);
                            UpdateMoreIndicator(panelPendingMore, txtPendingMoreLabel, _allPendingProcesses.Count, _showAllPending);
                            if (!_showAllPending)
                                PendingProcessesGrid.Height = CalculateDataGridHeight(_pendingProcesses.Count);
                        });
                }

                // ---- Tableau 2 : IP bloquées ----
                var blocked = await NetMonitorIpcClient.GetBlockedIps();
                if (blocked != null)
                {
                    string? key = GetSelectedBlockedKey();
                    _allBlockedIps = blocked
                        .OrderByDescending(x => x.BlockedAt)
                        .Select(b => new BlockedIpRow
                        {
                            IsOutbound          = b.IsOutbound,
                            Ip                  = b.Ip,
                            BlockedAt           = b.BlockedAt.ToLocalTime(),
                            Source              = b.Source,
                            Message             = b.Message,
                            Details             = b.Details,
                            Severity            = b.Severity,
                            IsProcess           = b.IsProcess,
                            ProcessPath         = b.ProcessPath,
                            ManualSeverity      = b.ManualSeverity,
                            ManualSeveritySetAt = b.ManualSeveritySetAt,
                            IsKnownScanner      = b.IsKnownScanner,
                            Country             = b.Country,        
                            CountryCode         = b.CountryCode,    
                            Isp                 = b.Isp,
                            Org                 = b.Org,  
                            ReverseDns          = b.ReverseDns,
                            Origin              = b.Origin ?? "Unknown",
                            Voie                = b.Voie,
                            Voies               = b.Voies,
                            IpsumNiveau         = b.IpsumNiveau
                        })
                        .ToList();

                    ApplyDisplayLimit(_blockedIps, _allBlockedIps, _showAllBlocked);
                    UpdateMoreIndicator(panelBlockedMore, txtBlockedMoreLabel, _allBlockedIps.Count, _showAllBlocked);
                    if (!_showAllBlocked)
                        BlockedIpsGrid.Height = CalculateDataGridHeight(_blockedIps.Count);
                    RestoreBlockedSelection(key);
                }

                // ---- Tableau 3 : historique ----
                var history = await NetMonitorIpcClient.GetAlerts();
                if (history != null)
                {
                    string? key = GetSelectedAlertKey(AlertsHistoryGrid);
                    _allAlertsHistory = history
                        .OrderByDescending(x => x.timestamp)
                        .Take(500)
                        .Select(a => new AlertRow
                        {
                            IsOutbound      = a.isOutbound,
                            Timestamp       = a.timestamp.ToLocalTime(),
                            Severity        = a.severity ?? "",
                            Source          = a.source ?? "",
                            Message         = a.message ?? "",
                            Details         = a.details,
                            RemoteIp        = a.remoteIp,
                            RemotePort      = a.remotePort,
                            LocalPort       = a.localPort,
                            Pid             = a.pid,
                            ProcessName     = a.processName,
                            ProcessPath     = a.processPath,
                            TrustReason     = a.trustReason,
                            IsKnownScanner  = a.isKnownScanner,
                            Country         = a.country,        
                            CountryCode     = a.countryCode,    
                            Isp             = a.isp,
                            Org             = a.org,            
                            ReverseDns      = a.reverseDns,
                            Origin          = a.origin ?? "Unknown",
                            Voie            = a.voie ?? "",
                            Voies           = a.voies ?? new List<string>(),
                            IpsumNiveau     = a.ipsumNiveau
                        })
                        .ToList();

                    ApplyDisplayLimit(_alertsHistory, _allAlertsHistory, _showAllHistory);
                    UpdateMoreIndicator(panelHistoryMore, txtHistoryMoreLabel, _allAlertsHistory.Count, _showAllHistory);
                    if (!_showAllHistory)
                        AlertsHistoryGrid.Height = CalculateDataGridHeight(_alertsHistory.Count);
                    RestoreAlertSelection(AlertsHistoryGrid, _alertsHistory, key);
                    PopulateDetectorCombo(cmbHistoryDetector, _alertsHistory.Select(a => a.Source));
                }

                // ---- Tableau 4 : audit (whitelist) — version groupée ----
                var audit = await NetMonitorIpcClient.GetAuditHistoryGroupedAsync();
                if (audit != null)
                {
                    // Clé composite pour restaurer la sélection après refresh
                    string? key = (AuditGrid.SelectedItem as AuditGroupedRow)?.GroupKey;

                    _allAuditGrouped = audit
                        .Select(a => new AuditGroupedRow
                        {
                            IsOutbound      = a.IsOutbound,
                            FirstSeen       = a.FirstSeen.ToLocalTime(),
                            LastSeen        = a.LastSeen.ToLocalTime(),
                            Count           = a.Count,
                            Severity        = a.Severity,
                            Source          = a.Source,
                            RemoteIp        = a.RemoteIp,
                            RemotePort      = a.RemotePort,
                            LocalPort       = a.LocalPort,
                            Pid             = a.Pid,
                            ProcessName     = a.ProcessName,
                            ProcessPath     = a.ProcessPath,
                            TrustReason     = a.TrustReason,
                            Details         = a.Details,
                            IsKnownScanner  = a.isKnownScanner,
                            Country         = a.Country,        
                            CountryCode     = a.CountryCode,    
                            Isp             = a.Isp,
                            Org             = a.Org,            
                            ReverseDns      = a.ReverseDns,
                            Origin          = a.Origin ?? "Unknown",
                            TrustedList     = a.TrustedList,
                            Voie            = a.Voie,
                            Voies           = a.Voies,
                            IpsumNiveau     = a.IpsumNiveau
                        })
                        .OrderByDescending(x => x.Count)
                        .ThenByDescending(x => x.LastSeen)
                        .ToList();

                    PopulateDetectorCombo(cmbAuditDetector, _allAuditGrouped.Select(a => a.Source));
                    AppliquerFiltreAudit();

                    // Restauration de sélection
                    if (!string.IsNullOrEmpty(key))
                    {
                        foreach (var item in _auditGrouped)
                        {
                            if (item.GroupKey == key) { AuditGrid.SelectedItem = item; break; }
                        }
                    }
                }

                // ---- Tentatives sur IP bloquée ----
                var retries = await NetMonitorIpcClient.GetBlockedIpRetriesAsync();
                if (retries != null)
                {
                    string? key = (BlockedRetriesGrid.SelectedItem as BlockedIpRetryRow)?.Ip;

                    _blockedRetries.Clear();
                    foreach (var r in retries
                        .OrderByDescending(x => x.RetryCount)
                        .ThenByDescending(x => x.LastRetryAt))
                    {
                        _blockedRetries.Add(new BlockedIpRetryRow
                        {
                            IsOutbound          = r.IsOutbound,
                            Ip                  = r.Ip,
                            OriginalDetector    = r.OriginalDetector,
                            BlockedAt           = r.BlockedAt.ToLocalTime(),
                            FirstRetryAt        = r.FirstRetryAt.ToLocalTime(),
                            LastRetryAt         = r.LastRetryAt.ToLocalTime(),
                            RetryCount          = r.RetryCount,
                            Severity            = r.Severity,
                            Country             = r.Country,           
                            CountryCode         = r.CountryCode,   
                            Isp                 = r.Isp,
                            Org                 = r.Org,
                            ReverseDns          = r.ReverseDns,
                            ManualSeverity      = r.ManualSeverity,
                            ManualSeveritySetAt = r.ManualSeveritySetAt,
                            Origin              = r.Origin ?? "Unknown",
                            Voie                = r.Voie,
                            Voies               = r.Voies,
                            IpsumNiveau         = r.IpsumNiveau
                        });
                    }

                    if (!string.IsNullOrEmpty(key))
                    {
                        foreach (var item in _blockedRetries)
                        {
                            if (item.Ip == key) { BlockedRetriesGrid.SelectedItem = item; break; }
                        }
                    }

                    txtBlockedRetriesSummary.Text = retries.Count == 0
                        ? "Aucune tentative détectée"
                        : $"{retries.Count} IP bloquée(s) ayant reçu du trafic";
                }

                // ---- Liste blanche ----
                await RefreshWhitelistAsync();

                // ---- Connexions ----
                var conns = await NetMonitorIpcClient.GetConnections();
                if (conns != null)
                {
                    string? key = GetSelectedConnectionKey();
                    _connections.Clear();
                    foreach (var c in conns.Take(300))
                    {
                        _connections.Add(new ConnectionRow
                        {
                            Timestamp = c.timestamp.ToLocalTime(),
                            Protocol = c.protocol ?? "Tcp",
                            LocalEndpoint = $"{c.localIp}:{c.localPort}",
                            RemoteEndpoint = $"{c.remoteIp}:{c.remotePort}",
                            Pid = c.pid,
                            ProcessName = c.processName ?? ""
                        });
                    }
                    RestoreConnectionSelection(key);
                    txtConnectionCount.Text = $"{_connections.Count} connexion(s) récente(s)";
                }

                txtLastUpdate.Text = $"Mise à jour : {DateTime.Now:HH:mm:ss}";

                await RafraichirGeoIpAsync();

                RestoreScrollAsync(ActiveIntrusionsGrid, activeOffset);
                RestoreScrollAsync(BlockedIpsGrid, blockedOffset);
                RestoreScrollAsync(AlertsHistoryGrid, historyOffset);
                RestoreScrollAsync(AuditGrid, auditOffset);
                RestoreScrollAsync(ConnectionsGrid, connsOffset);

                RestoreActiveTabScroll(_lastGlobalScroll);
            }
            catch (Exception ex)
            {
                StatusText.Text = (LanguageManager.Get("Erreur :") ?? "Erreur :") + " " + ex.Message;
            }
            finally
            {
                _isRefreshing = false;
            }
        }

        // ------------------------------------------------------------
        //  Helpers "Voir plus"
        // ------------------------------------------------------------
        private void ApplyDisplayLimit<T>(
            ObservableCollection<T> target, List<T> source, bool showAll)
        {
            target.Clear();
            var items = showAll ? source : source.Take(DisplayLimit);
            foreach (var item in items) target.Add(item);
        }

        private void UpdateMoreIndicator(
            StackPanel container, TextBlock label, int total, bool expanded)
        {
            if (total <= DisplayLimit)
            {
                container.Visibility = Visibility.Collapsed;
                return;
            }
            container.Visibility = Visibility.Visible;
            label.Text = expanded
                ? $"▲  {total} / {total}"
                : $"▼  {DisplayLimit} / {total}";
        }

        private void ToggleActiveMore_Click(object sender, RoutedEventArgs e)
        {
            _showAllActive = !_showAllActive;
            ApplyDisplayLimit(_activeIntrusions, _allActiveGrouped, _showAllActive);
            UpdateMoreIndicator(panelActiveMore, txtActiveMoreLabel, _allActiveGrouped.Count, _showAllActive);

            if (_showAllActive)
            {
                ActiveIntrusionsGrid.Height = double.NaN;   // Auto
                ActiveIntrusionsGrid.MaxHeight = 700;
            }
            else
            {
                ActiveIntrusionsGrid.MaxHeight = double.PositiveInfinity;
                ActiveIntrusionsGrid.Height = CalculateDataGridHeight(_activeIntrusions.Count);
            }
        }

        private void ToggleBlockedMore_Click(object sender, RoutedEventArgs e)
        {
            _showAllBlocked = !_showAllBlocked;
            ApplyDisplayLimit(_blockedIps, _allBlockedIps, _showAllBlocked);
            UpdateMoreIndicator(panelBlockedMore, txtBlockedMoreLabel, _allBlockedIps.Count, _showAllBlocked);

            if (_showAllBlocked)
            {
                BlockedIpsGrid.Height = double.NaN;
                BlockedIpsGrid.MaxHeight = 700;
            }
            else
            {
                BlockedIpsGrid.MaxHeight = double.PositiveInfinity;
                BlockedIpsGrid.Height = CalculateDataGridHeight(_blockedIps.Count);
            }
        }

        private void ToggleHistoryMore_Click(object sender, RoutedEventArgs e)
        {
            _showAllHistory = !_showAllHistory;
            ApplyDisplayLimit(_alertsHistory, _allAlertsHistory, _showAllHistory);
            UpdateMoreIndicator(panelHistoryMore, txtHistoryMoreLabel, _allAlertsHistory.Count, _showAllHistory);

            if (_showAllHistory)
            {
                AlertsHistoryGrid.Height = double.NaN;
                AlertsHistoryGrid.MaxHeight = 700;
            }
            else
            {
                AlertsHistoryGrid.MaxHeight = double.PositiveInfinity;
                AlertsHistoryGrid.Height = CalculateDataGridHeight(_alertsHistory.Count);
            }
        }

        private void ToggleAuditMore_Click(object sender, RoutedEventArgs e)
        {
            _showAllAudit = !_showAllAudit;

            if (_showAllAudit)
            {
                AuditGrid.Height = double.NaN;
                AuditGrid.MaxHeight = 700;
            }
            else
            {
                AuditGrid.MaxHeight = double.PositiveInfinity;
            }

            AppliquerFiltreAudit();
        }

        /// <summary>
        /// Reconstruit la liste affichée de l'audit : le filtre (détecteur, recherche)
        /// porte sur la liste COMPLÈTE, pas seulement sur les 12 lignes visibles —
        /// sinon un détecteur rare (PortGuard…) restait introuvable tant que le
        /// tableau n'était pas déplié. La limite d'affichage s'applique ensuite
        /// au résultat filtré.
        /// </summary>
        private void AppliquerFiltreAudit()
        {
            string detecteur = cmbAuditDetector.SelectedIndex > 0
                ? (cmbAuditDetector.SelectedItem?.ToString() ?? "")
                : "";
            string recherche = (txtAuditSearch.Text ?? "").Trim().ToLowerInvariant();

            IEnumerable<AuditGroupedRow> liste = _allAuditGrouped;

            if (detecteur.Length > 0)
                liste = liste.Where(r => string.Equals(r.Source, detecteur, StringComparison.OrdinalIgnoreCase));

            if (recherche.Length > 0)
                liste = liste.Where(r =>
                    $"{r.RemoteIp} {r.ProcessName} {r.TrustReason} {r.Details} {r.Source}"
                        .ToLowerInvariant().Contains(recherche));

            var resultat = liste.ToList();

            // Tri par clic sur un en-tête : il doit porter sur la liste complète,
            // avant la limite des 12 lignes — sinon trier par Date ne réordonnait
            // que les 12 lignes déjà affichées (les plus anciennes).
            var colTrie = AuditGrid.Columns.FirstOrDefault(c => c.SortDirection != null);
            if (colTrie != null && !string.IsNullOrEmpty(colTrie.SortMemberPath))
            {
                var prop = typeof(AuditGroupedRow).GetProperty(colTrie.SortMemberPath);
                if (prop != null)
                {
                    bool desc = colTrie.SortDirection == ListSortDirection.Descending;
                    resultat = (desc
                        ? resultat.OrderByDescending(r => prop.GetValue(r))
                        : resultat.OrderBy(r => prop.GetValue(r))).ToList();
                }
            }

            _auditGrouped.Clear();
            foreach (var item in (_showAllAudit ? resultat : resultat.Take(DisplayLimit)))
                _auditGrouped.Add(item);

            UpdateMoreIndicator(panelAuditMore, txtAuditMoreLabel, resultat.Count, _showAllAudit);

            if (!_showAllAudit)
                AuditGrid.Height = CalculateDataGridHeight(_auditGrouped.Count);

            UpdateFilterCount(AuditGrid, lblAuditFilterCount, _auditGrouped.Count);
        }

        private static int SeverityRank(string? severity) => severity switch
        {
            "Critical" => 10,
            "High"     => 9,
            "Warning"  => 8,
            "Info"     => 7,
            "ToCheck"  => 6,
            "Crawler"  => 5,
            "Bot"      => 4,
            "Safe"     => 3,
            "Trusted"  => 2,
            "Whitelist"=> 1,
            "Whitelisted" => 1,
            _ => 0
        };

        // ------------------------------------------------------------
        //  Restauration des sélections
        // ------------------------------------------------------------
        private static string? GetSelectedAlertKey(DataGrid grid)
        {
            if (grid.SelectedItem is not AlertRow row) return null;
            return $"{row.Timestamp:O}|{row.Source}|{row.RemoteIp}|{row.Message}";
        }

        private static void RestoreAlertSelection(DataGrid grid,
            ObservableCollection<AlertRow> source, string? key)
        {
            if (string.IsNullOrEmpty(key)) return;

            foreach (var item in source)
            {
                if ($"{item.Timestamp:O}|{item.Source}|{item.RemoteIp}|{item.Message}" == key)
                {
                    grid.SelectedItem = item;
                    return;
                }
            }
        }

        private string? GetSelectedBlockedKey()
        {
            if (BlockedIpsGrid.SelectedItem is not BlockedIpRow row) return null;
            return $"{row.Ip}|{row.BlockedAt:O}";
        }

        private void RestoreBlockedSelection(string? key)
        {
            if (string.IsNullOrEmpty(key)) return;

            foreach (var item in _blockedIps)
            {
                if ($"{item.Ip}|{item.BlockedAt:O}" == key)
                {
                    BlockedIpsGrid.SelectedItem = item;
                    return;
                }
            }
        }

        private string? GetSelectedConnectionKey()
        {
            if (ConnectionsGrid.SelectedItem is not ConnectionRow row) return null;
            return $"{row.Timestamp:O}|{row.LocalEndpoint}|{row.RemoteEndpoint}|{row.Pid}";
        }

        private void RestoreConnectionSelection(string? key)
        {
            if (string.IsNullOrEmpty(key)) return;

            foreach (var item in _connections)
            {
                if ($"{item.Timestamp:O}|{item.LocalEndpoint}|{item.RemoteEndpoint}|{item.Pid}" == key)
                {
                    ConnectionsGrid.SelectedItem = item;
                    return;
                }
            }
        }

        private static void PopulateDetectorCombo(System.Windows.Controls.ComboBox combo, IEnumerable<string> sources)
        {
            string? currentSelection = combo.SelectedIndex > 0
                ? combo.SelectedItem?.ToString()
                : null;

            var distinct = sources
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Distinct()
                .OrderBy(s => s)
                .ToList();

            // Évite le clignotement : ne recharge que si la liste a changé
            if (combo.Items.Count - 1 == distinct.Count &&
                combo.Items.Cast<object>().Skip(1).Select(o => o.ToString()).SequenceEqual(distinct))
                return;

            combo.Items.Clear();
            combo.Items.Add(LanguageManager.Get("Toutes") ?? "Toutes");
            foreach (var s in distinct) combo.Items.Add(s);

            // Restaure la sélection si elle existe encore
            if (currentSelection != null && distinct.Contains(currentSelection))
                combo.SelectedItem = currentSelection;
            else
                combo.SelectedIndex = 0;
        }

        private async void ChangeRetrySeverity_Click(object sender, RoutedEventArgs e)
        {
            if (BlockedRetriesGrid.SelectedItem is not BlockedIpRetryRow row)
            {
                Boite.Show(this, 
                    LanguageManager.Get("Sélectionnez d'abord une IP dans le tableau des interceptions.") ?? "Sélectionnez d'abord une IP dans le tableau des interceptions.",
                    LanguageManager.Get("NetMonitor") ?? "NetMonitor", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var picker = new SeverityPickerWindow(row.Ip, row.Severity, row.HasManualSeverity) { Owner = this };
            if (picker.ShowDialog() != true) return;

            SetBusy($"Changement de sévérité de {row.Ip}…");
            bool ok = await NetMonitorIpcClient.SetManualSeverityAsync(row.Ip, picker.SelectedSeverity);
            ClearBusy();

            if (!ok)
            {
                Boite.Show(this, LanguageManager.Get("Échec du changement de sévérité.") ?? "Échec du changement de sévérité.", "NetMonitor", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }
            await RefreshSafe();
        }

        private async void AddPatternFromRetry_Click(object sender, RoutedEventArgs e)
        {
            if (BlockedRetriesGrid.SelectedItem is not BlockedIpRetryRow retryRow)
            {
                Boite.Show(this, 
                    LanguageManager.Get("Sélectionnez d'abord une IP dans le tableau des interceptions.") ?? "Sélectionnez d'abord une IP dans le tableau des interceptions.",
                    LanguageManager.Get("NetMonitor") ?? "NetMonitor", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            // On crée un faux BlockedIpRow pour réutiliser la même popup
            var tempRow = new BlockedIpRow
            {
                Ip = retryRow.Ip,
                Isp = retryRow.Isp,
                Org = retryRow.Org,
                ReverseDns = retryRow.ReverseDns
            };

            var picker = new PatternPickerWindow(tempRow) { Owner = this };
            if (picker.ShowDialog() != true) return;

            SetBusy($"Ajout du pattern '{picker.SelectedValue}' à la liste '{picker.SelectedList}'…");

            bool ok = await NetMonitorIpcClient.AddPatternAsync(picker.SelectedList, picker.SelectedValue);
            ClearBusy();

            if (!ok)
            {
                Boite.Show(this, 
                    LanguageManager.Get("Échec de l'ajout du pattern.\nLe service n'a peut-être pas pu être notifié.") ?? "Échec de l'ajout du pattern.\nLe service n'a peut-être pas pu être notifié.",
                    LanguageManager.Get("NetMonitor") ?? "NetMonitor", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            await RefreshSafe();
        }

        /// <summary>
        /// Remise à zéro complète. Deux confirmations : la première dit ce qui sera
        /// effacé, la seconde vérifie qu on a bien lu. Ensuite le service redémarre
        /// avec ses réglages d usine, et la fenêtre se ferme.
        /// </summary>
        private async void btnResetAll_Click(object sender, RoutedEventArgs e)
        {
            var textes = new[]
            {
                "Remettre NetMonitor dans son état d'installation ?",
                "",
                "Cette action est IRRÉVERSIBLE. Elle va :",
                "  • libérer toutes les IP bloquées et vider les règles NetMonitor du pare-feu",
                "  • vider l'historique des alertes, l'audit et les intrusions actives",
                "  • supprimer les fichiers d'état du dossier NetMonitor",
                "  • remettre tous les réglages à leurs valeurs par défaut",
                "",
                "Le serveur web n'est pas touché : port, identifiants et appareils de confiance sont conservés.",
                "",
                "Continuer ?"
            };

            if (Boite.Show(this, Assembler(textes),
                    LanguageManager.Get("Réinitialisation complète") ?? "Réinitialisation complète",
                    MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;

            string texteSecond = Assembler(new[]
            {
                "Êtes-vous certain ?",
                "",
                "Les IP bloquées, l'historique et les réglages seront perdus définitivement."
            });

            if (Boite.Show(this, texteSecond,
                    LanguageManager.Get("Êtes-vous certain ?") ?? "Êtes-vous certain ?",
                    MessageBoxButton.YesNo, MessageBoxImage.Error) != MessageBoxResult.Yes)
                return;

            SetBusy(LanguageManager.Get("Réinitialisation en cours…") ?? "Réinitialisation en cours…");

            ResetAllDto? bilan = null;

            try
            {
                bilan = await NetMonitorIpcClient.ResetAllAsync();
            }
            catch (Exception ex)
            {
                CoreLog.Warn("[RESET] " + ex.Message);
            }

            ClearBusy();

            if (bilan == null)
            {
                Boite.Show(this,
                    Assembler(new[]
                    {
                        "La réinitialisation a échoué.",
                        "Vérifiez le journal du service."
                    }),
                    LanguageManager.Get("NetMonitor") ?? "NetMonitor",
                    MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            Boite.Show(this, Assembler(new[]
                {
                    string.Format("Réinitialisation terminée : {0} IP(s) libérée(s), {1} fichier(s) supprimé(s).",
                                  bilan.ipsLiberees, bilan.fichiersSupprimes),
                    "",
                    "Le service redémarre. Cette fenêtre va se fermer."
                }),
                LanguageManager.Get("NetMonitor") ?? "NetMonitor",
                MessageBoxButton.OK, MessageBoxImage.Information);

            // Le service se relance de lui-même : l interface n a pas les droits
            // pour piloter sa tâche planifiée, qui tourne en SYSTEM.
            if (!await AttendreServiceAsync())            {
                Boite.Show(this, Assembler(new[]
                    {
                        "Le service n a pas répondu après la réinitialisation.",
                        "Démarrez-le depuis MCEMonitor, ou redémarrez la machine."
                    }),
                    LanguageManager.Get("NetMonitor") ?? "NetMonitor",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }

            // Réinitialisation demandée : la fermeture est voulue, elle ne doit pas
            // être bloquée par un avertissement de modifications non enregistrées.
            _fermetureVoulue = true;

            Application.Current.Shutdown();
        }

        /// <summary>
        /// Attend le retour du service, qui se relance lui-même après la
        /// réinitialisation. Trente secondes suffisent largement.
        /// </summary>
        private static async Task<bool> AttendreServiceAsync()
        {
            for (int essai = 0; essai < 30; essai++)
            {
                await Task.Delay(1000);

                try
                {
                    if (await NetMonitorIpcClient.GetStatus() != null) return true;
                }
                catch { /* pas encore revenu */ }
            }

            return false;
        }

        /// <summary>Assemble des lignes déjà traduites, séparées par des retours à la ligne.</summary>
        private static string Assembler(string[] lignes)
            => string.Join("\n", lignes.Select(l =>
                   string.IsNullOrEmpty(l) ? l : (LanguageManager.Get(l) ?? l)));

        private async void btnRestoreDefaultPatterns_Click(object sender, RoutedEventArgs e)
        {
            var confirm = Boite.Show(this, 
                (LanguageManager.Get("Restaurer TOUTES les listes de patterns à leurs valeurs d'origine ?\n\n") ?? "Restaurer TOUTES les listes de patterns à leurs valeurs d'origine ?\n\n") +
                (LanguageManager.Get("Cela va écraser :\n") ?? "Cela va écraser :\n") +
                (LanguageManager.Get("  • SafePatterns\n") ?? "  • SafePatterns\n") +
                (LanguageManager.Get("  • CriticalPatterns\n") ?? "  • CriticalPatterns\n") +
                (LanguageManager.Get("  • ScannerPatterns\n") ?? "  • ScannerPatterns\n") +
                (LanguageManager.Get("  • CrawlerPatterns\n") ?? "  • CrawlerPatterns\n") +
                (LanguageManager.Get("  • WhitelistPatterns\n") ?? "  • WhitelistPatterns\n") +
                (LanguageManager.Get("  • IgnoredNetworks\n\n") ?? "  • IgnoredNetworks\n\n") +
                (LanguageManager.Get("⚠ Vos personnalisations seront PERDUES.\n") ?? "⚠ Vos personnalisations seront PERDUES.\n") +
                LanguageManager.Get("Les autres réglages (AutoBlock, Web, etc.) ne sont pas touchés.") ?? "Les autres réglages (AutoBlock, Web, etc.) ne sont pas touchés.",
                LanguageManager.Get("Confirmation - Zone de danger") ?? "Confirmation - Zone de danger",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (confirm != MessageBoxResult.Yes) return;

            SetBusy("Restauration des patterns par défaut…");
            bool ok = await NetMonitorIpcClient.RestoreDefaultPatternsAsync();
            ClearBusy();

            if (ok)
            {
                Boite.Show(this, 
                    (LanguageManager.Get("Les listes de patterns ont été restaurées aux valeurs par défaut.\n") ?? "Les listes de patterns ont été restaurées aux valeurs par défaut.\n") +
                    LanguageManager.Get("Le service a rechargé la configuration à chaud.") ?? "Le service a rechargé la configuration à chaud.",
                    LanguageManager.Get("NetMonitor") ?? "NetMonitor", MessageBoxButton.OK, MessageBoxImage.Information);
                // Recharge l'UI pour voir les nouveaux patterns
                LoadSettings();
            }
            else
            {
                Boite.Show(this, 
                    LanguageManager.Get("Échec de la restauration.\nVérifiez le journal du service.") ?? "Échec de la restauration.\nVérifiez le journal du service.",
                    LanguageManager.Get("NetMonitor") ?? "NetMonitor", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }


        private async void btnClearAllBlockedIps_Click(object sender, RoutedEventArgs e)
        {
            var confirm = Boite.Show(this, 
                (LanguageManager.Get("Êtes-vous certain de vouloir libérer TOUTES les IP bloquées du pare-feu ?\n\n") ?? "Êtes-vous certain de vouloir libérer TOUTES les IP bloquées du pare-feu ?\n\n") +
                (LanguageManager.Get("Vous serez de nouveau ouvert sur toutes les IPs.\n\n") ?? "Vous serez de nouveau ouvert sur toutes les IPs.\n\n") +
                (LanguageManager.Get("⚠ Cette action est irréversible.\n") ?? "⚠ Cette action est irréversible.\n") +
                LanguageManager.Get("(Les processus bloqués sont conservés.)") ?? "(Les processus bloqués sont conservés.)",
                LanguageManager.Get("Confirmation - Zone de danger") ?? "Confirmation - Zone de danger",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (confirm != MessageBoxResult.Yes) return;

            SetBusy("Libération de toutes les IP bloquées…");
            bool ok = await NetMonitorIpcClient.ClearAllBlockedIpsAsync();
            ClearBusy();

            if (ok)
            {
                Boite.Show(this, 
                    (LanguageManager.Get("Toutes les IP ont été libérées du pare-feu.\n") ?? "Toutes les IP ont été libérées du pare-feu.\n") +
                    LanguageManager.Get("Les compteurs de tentatives ont également été vidés.") ?? "Les compteurs de tentatives ont également été vidés.",
                    LanguageManager.Get("NetMonitor") ?? "NetMonitor", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else
            {
                Boite.Show(this, 
                    (LanguageManager.Get("Échec de la libération des IPs.\n") ?? "Échec de la libération des IPs.\n") +
                    LanguageManager.Get("Vérifiez le journal du service pour plus de détails.") ?? "Vérifiez le journal du service pour plus de détails.",
                    LanguageManager.Get("NetMonitor") ?? "NetMonitor", MessageBoxButton.OK, MessageBoxImage.Error);
            }

            await RefreshSafe();
        }

        // ============================================================
        //  Appareils de confiance
        // ============================================================
        private async void RefreshTrustedDevices_Click(object sender, RoutedEventArgs e)
        {
            ReprendreAutoRefresh();
            await RefreshTrustedDevicesAsync();
        }

        private async Task RefreshTrustedDevicesAsync()
        {
            var devices = await NetMonitorIpcClient.GetTrustedDevicesAsync();

            _trustedDevices.Clear();
            if (devices != null)
            {
                foreach (var d in devices)
                {
                    _trustedDevices.Add(new TrustedDeviceRow
                    {
                        Fingerprint = d.Fingerprint,
                        UserAgent   = d.UserAgent,
                        CreatedAt   = d.CreatedAt,
                        ExpiresAt   = d.ExpiresAt
                    });
                }
            }

            txtTrustedDevicesSummary.Text = _trustedDevices.Count == 0
                ? "Aucun appareil de confiance"
                : $"{_trustedDevices.Count} appareil(s) mémorisé(s)";
        }

        private async void RevokeTrustedDevice_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button btn || btn.Tag is not string fingerprint) return;

            var confirm = Boite.Show(this, 
                (LanguageManager.Get("Révoquer cet appareil ?\n\n") ?? "Révoquer cet appareil ?\n\n") +
                LanguageManager.Get("Il devra repasser l'OTP à sa prochaine connexion.") ?? "Il devra repasser l'OTP à sa prochaine connexion.",
                LanguageManager.Get("Confirmation") ?? "Confirmation", MessageBoxButton.YesNo, MessageBoxImage.Question);

            if (confirm != MessageBoxResult.Yes) return;

            SetBusy("Révocation en cours…");
            bool ok = await NetMonitorIpcClient.RevokeTrustedDeviceAsync(fingerprint);
            ClearBusy();

            if (!ok)
            {
                Boite.Show(this, LanguageManager.Get("Échec de la révocation.") ?? "Échec de la révocation.", "NetMonitor",
                    MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            await RefreshTrustedDevicesAsync();
        }

        private async void RevokeAllTrustedDevices_Click(object sender, RoutedEventArgs e)
        {
            if (_trustedDevices.Count == 0)
            {
                Boite.Show(this, LanguageManager.Get("Aucun appareil à révoquer.") ?? "Aucun appareil à révoquer.", "NetMonitor",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var confirm = Boite.Show(this, 
                string.Format(LanguageManager.Get("Révoquer TOUS les {0} appareils de confiance ?") ?? "Révoquer TOUS les {0} appareils de confiance ?", _trustedDevices.Count) + "\n\n" +
                (LanguageManager.Get("Tous les appareils devront repasser l'OTP à leur prochaine connexion.\n") ?? "Tous les appareils devront repasser l'OTP à leur prochaine connexion.\n") +
                LanguageManager.Get("⚠ Cette action est irréversible.") ?? "⚠ Cette action est irréversible.",
                LanguageManager.Get("Confirmation - Tout révoquer") ?? "Confirmation - Tout révoquer",
                MessageBoxButton.YesNo, MessageBoxImage.Warning);

            if (confirm != MessageBoxResult.Yes) return;

            SetBusy("Révocation totale en cours…");
            bool ok = await NetMonitorIpcClient.RevokeTrustedDevicesAsync();
            ClearBusy();

            if (!ok)
            {
                Boite.Show(this, LanguageManager.Get("Échec de la révocation totale.") ?? "Échec de la révocation totale.", "NetMonitor",
                    MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            Boite.Show(this, LanguageManager.Get("Tous les appareils de confiance ont été révoqués.") ?? "Tous les appareils de confiance ont été révoqués.",
                LanguageManager.Get("NetMonitor") ?? "NetMonitor", MessageBoxButton.OK, MessageBoxImage.Information);

            await RefreshTrustedDevicesAsync();
        }
                
        // ------------------------------------------------------------
        //  Boutons : tableau 1 (intrusions actives)
        // ------------------------------------------------------------
        private async void Refresh_Click(object sender, RoutedEventArgs e)
        {
            ReprendreAutoRefresh();
            await RefreshSafe();
        }

        private async void BlockSelected_Click(object sender, RoutedEventArgs e)
        {
            if (ActiveIntrusionsGrid.SelectedItem is not GroupedAlertRow row)
            {
                Boite.Show(this, 
                    LanguageManager.Get("Sélectionnez d'abord une intrusion dans le tableau du haut.") ?? "Sélectionnez d'abord une intrusion dans le tableau du haut.",
                    LanguageManager.Get("NetMonitor") ?? "NetMonitor", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            string? ip = row.RemoteIp ?? ExtractIpFromMessage(row.Message);

            if (string.IsNullOrWhiteSpace(ip))
            {
                Boite.Show(this, 
                    LanguageManager.Get("Impossible d'extraire une adresse IP depuis cette ligne.") ?? "Impossible d'extraire une adresse IP depuis cette ligne.",
                    LanguageManager.Get("NetMonitor") ?? "NetMonitor", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var confirm = Boite.Show(this, 
                string.Format(LanguageManager.Get("Bloquer définitivement l'adresse IP {0} via le pare-feu Windows ?") ?? "Bloquer définitivement l'adresse IP {0} via le pare-feu Windows ?", ip) + "\n\n" +
                (LanguageManager.Get("Deux règles seront créées (entrée + sortie).\n") ?? "Deux règles seront créées (entrée + sortie).\n") +
                LanguageManager.Get("L'IP passera dans le tableau « IP bloquées ».") ?? "L'IP passera dans le tableau « IP bloquées ».",
                LanguageManager.Get("Confirmation") ?? "Confirmation", MessageBoxButton.YesNo, MessageBoxImage.Warning);

            if (confirm != MessageBoxResult.Yes) return;

            string primaryDetector = row.Detectors?
                .Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim())
                .FirstOrDefault() ?? "-";

            SetBusy($"Blocage de {ip} en cours…");

            var (ok, errorMsg) = await NetMonitorIpcClient.BlockIpWithResultAsync(
                ip, primaryDetector, row.Message, null, row.Severity, row.Origin);

            ClearBusy();

            if (ok)
            {
                Boite.Show(this, 
                    string.Format(LanguageManager.Get("IP {0} bloquée par le pare-feu.") ?? "IP {0} bloquée par le pare-feu.", ip),
                    LanguageManager.Get("NetMonitor") ?? "NetMonitor", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else
            {
                Boite.Show(this, 
                    string.Format(LanguageManager.Get("Échec du blocage de {0}.") ?? "Échec du blocage de {0}.", ip) + "\n\n" + errorMsg,
                    LanguageManager.Get("NetMonitor") ?? "NetMonitor", MessageBoxButton.OK, MessageBoxImage.Error);
            }

            await RefreshSafe();
        }

        private async void WhitelistSelectedProcess_Click(object sender, RoutedEventArgs e)
        {
            if (PendingProcessesGrid.SelectedItem is not PendingProcessRow row) return;

            var confirm = Boite.Show(this, 
                (LanguageManager.Get("Ajouter ce processus à la liste blanche ?") ?? "Ajouter ce processus à la liste blanche ?") + "\n\n" + row.ProcessPath + "\n\n" +
                LanguageManager.Get("Il ne sera plus jamais détecté comme non approuvé.") ?? "Il ne sera plus jamais détecté comme non approuvé.",
                LanguageManager.Get("Confirmation") ?? "Confirmation", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (confirm != MessageBoxResult.Yes) return;

            SetBusy("Ajout à la liste blanche en cours…");

            bool ok = await NetMonitorIpcClient.WhitelistProcessAsync(row.ProcessPath);

            ClearBusy();

            Boite.Show(this, ok ? "Processus ajouté à la liste blanche." : "Échec de l'ajout.",
                LanguageManager.Get("NetMonitor") ?? "NetMonitor", MessageBoxButton.OK,
                ok ? MessageBoxImage.Information : MessageBoxImage.Error);
            await RefreshSafe();
        }

        /// <summary>
        /// Autorise le processus par son seul chemin : ni empreinte ni signature ne
        /// seront plus comparées, donc une recompilation ne le ramènera plus dans la
        /// liste. La confirmation dit ce qu'on perd, et l'entrée reste retirable
        /// depuis la liste blanche.
        /// </summary>
        private async void AllowProcessByPath_Click(object sender, RoutedEventArgs e)
        {
            if (PendingProcessesGrid.SelectedItem is not PendingProcessRow row) return;

            var confirm = Boite.Show(this,
                (LanguageManager.Get("Attention : vous prenez le risque de laisser passer un processus qui peut devenir dangereux. Il ne sera plus contrôlé.")
                    ?? "Attention : vous prenez le risque de laisser passer un processus qui peut devenir dangereux. Il ne sera plus contrôlé.")
                + "\n\n" + row.ProcessPath + "\n\n" +
                (LanguageManager.Get("Voulez-vous poursuivre ?") ?? "Voulez-vous poursuivre ?")
                + "\n\n" +
                (LanguageManager.Get("Pour revenir en arrière, retirez l entrée de la liste blanche : le processus sera de nouveau contrôlé.")
                    ?? "Pour revenir en arrière, retirez l entrée de la liste blanche : le processus sera de nouveau contrôlé."),
                LanguageManager.Get("Toujours autoriser") ?? "Toujours autoriser",
                MessageBoxButton.YesNo, MessageBoxImage.Warning);

            if (confirm != MessageBoxResult.Yes) return;

            SetBusy("Autorisation par chemin en cours…");

            bool ok = await NetMonitorIpcClient.AllowProcessPathAsync(row.ProcessPath);

            ClearBusy();

            Boite.Show(this,
                ok
                    ? (LanguageManager.Get("Processus autorisé par son chemin. Il ne sera plus contrôlé.")
                        ?? "Processus autorisé par son chemin. Il ne sera plus contrôlé.")
                    : (LanguageManager.Get("Échec de l autorisation.") ?? "Échec de l autorisation."),
                LanguageManager.Get("NetMonitor") ?? "NetMonitor", MessageBoxButton.OK,
                ok ? MessageBoxImage.Warning : MessageBoxImage.Error);

            await RefreshSafe();
        }

        private async void DismissPendingProcess_Click(object sender, RoutedEventArgs e)
        {
            if (PendingProcessesGrid.SelectedItem is not PendingProcessRow row) return;

            var confirm = Boite.Show(this, 
                (LanguageManager.Get("Retirer ce processus de la liste d'attente ?") ?? "Retirer ce processus de la liste d'attente ?") + "\n\n" + row.ProcessPath + "\n\n" +
                LanguageManager.Get("Il ne sera ni autorisé (whitelist) ni bloqué. S'il réapparaît, il sera à nouveau listé.") ?? "Il ne sera ni autorisé (whitelist) ni bloqué. S'il réapparaît, il sera à nouveau listé.",
                LanguageManager.Get("Confirmation") ?? "Confirmation", MessageBoxButton.YesNo, MessageBoxImage.Question);

            if (confirm != MessageBoxResult.Yes) return;

            SetBusy("Retrait du processus en cours...");

            bool ok = await NetMonitorIpcClient.DismissPendingProcessAsync(row.ProcessPath);

            ClearBusy();

            if (!ok)
            {
                Boite.Show(this, 
                    LanguageManager.Get("Échec du retrait. Le processus a peut-être déjà disparu ou le service n'a pas répondu.") ?? "Échec du retrait. Le processus a peut-être déjà disparu ou le service n'a pas répondu.",
                    LanguageManager.Get("NetMonitor") ?? "NetMonitor", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            await RefreshSafe();
        }
        
        private async void BlockSelectedProcess_Click(object sender, RoutedEventArgs e)
        {
            if (PendingProcessesGrid.SelectedItem is not PendingProcessRow row) return;

            var confirm = Boite.Show(this, 
                (LanguageManager.Get("Bloquer ce processus via le pare-feu Windows ?") ?? "Bloquer ce processus via le pare-feu Windows ?") + "\n\n" + row.ProcessPath + "\n\n" +
                LanguageManager.Get("Une règle sortante sera créée pour ce programme.") ?? "Une règle sortante sera créée pour ce programme.",
                LanguageManager.Get("Confirmation") ?? "Confirmation", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (confirm != MessageBoxResult.Yes) return;

            SetBusy("Blocage du processus en cours…");

            var (ok, err) = await NetMonitorIpcClient.BlockProcessWithResultAsync(row.ProcessPath);

            ClearBusy();

            Boite.Show(this, ok ? "Processus bloqué." : $"Échec du blocage.\n\n{err}",
                LanguageManager.Get("NetMonitor") ?? "NetMonitor", MessageBoxButton.OK,
                ok ? MessageBoxImage.Information : MessageBoxImage.Error);
            await RefreshSafe();
        }

        private void TogglePendingMore_Click(object sender, RoutedEventArgs e)
        {
            _showAllPending = !_showAllPending;
            ApplyDisplayLimit(_pendingProcesses, _allPendingProcesses, _showAllPending);
            UpdateMoreIndicator(panelPendingMore, txtPendingMoreLabel, _allPendingProcesses.Count, _showAllPending);
        }

        private async void ClearActive_Click(object sender, RoutedEventArgs e)
        {
            var confirm = Boite.Show(this, 
                (LanguageManager.Get("Vider la liste des intrusions détectées ?\n\n") ?? "Vider la liste des intrusions détectées ?\n\n") +
                LanguageManager.Get("Les IP bloquées (tableau 2) et l'historique (tableau 3) sont conservés.") ?? "Les IP bloquées (tableau 2) et l'historique (tableau 3) sont conservés.",
                LanguageManager.Get("Confirmation") ?? "Confirmation", MessageBoxButton.YesNo, MessageBoxImage.Question);

            if (confirm != MessageBoxResult.Yes) return;

            await NetMonitorIpcClient.ClearActiveIntrusionsAsync();
            await RefreshSafe();
        }

        // ------------------------------------------------------------
        //  Boutons : tableau 2 (IP bloquées)
        // ------------------------------------------------------------
        private async void UnblockSelected_Click(object sender, RoutedEventArgs e)
        {
            string? ip = null;

            if (BlockedIpsGrid.SelectedItem is BlockedIpRow row)
                ip = row.Ip;

            if (string.IsNullOrWhiteSpace(ip))
            {
                var dlg = new InputBoxWindow("Débloquer une IP",
                    LanguageManager.Get("Entrez l'adresse IP à débloquer :") ?? "Entrez l'adresse IP à débloquer :");
                if (dlg.ShowDialog() == true)
                    ip = dlg.Value;
            }

            if (string.IsNullOrWhiteSpace(ip)) return;

            var confirm = Boite.Show(this, 
                string.Format(LanguageManager.Get("Retirer les règles de blocage pour l'adresse IP {0} ?") ?? "Retirer les règles de blocage pour l'adresse IP {0} ?", ip),
                LanguageManager.Get("Confirmation") ?? "Confirmation", MessageBoxButton.YesNo, MessageBoxImage.Question);

            if (confirm != MessageBoxResult.Yes) return;

            SetBusy($"Déblocage de {ip} en cours…");

            bool ok = await NetMonitorIpcClient.UnblockIpAsync(ip);

            ClearBusy();

            Boite.Show(this, 
                ok
                    ? string.Format(LanguageManager.Get("IP {0} débloquée.") ?? "IP {0} débloquée.", ip)
                    : string.Format(LanguageManager.Get("Échec du déblocage de {0}.") ?? "Échec du déblocage de {0}.", ip),
                LanguageManager.Get("NetMonitor") ?? "NetMonitor", MessageBoxButton.OK,
                ok ? MessageBoxImage.Information : MessageBoxImage.Error);

            await RefreshSafe();
        }

        // ------------------------------------------------------------
        //  Bouton : réanalyse des blocages existants
        // ------------------------------------------------------------
        private async void ReanalyzeBlocked_Click(object sender, RoutedEventArgs e)
        {
            SetBusy("Réanalyse des blocages en cours…");

            var report = await NetMonitorIpcClient.ReevaluateBlockedAsync();

            ClearBusy();

            if (report == null)
            {
                Boite.Show(this, 
                    LanguageManager.Get("Le service n'a pas répondu. Vérifiez qu'il est démarré.") ?? "Le service n'a pas répondu. Vérifiez qu'il est démarré.",
                    LanguageManager.Get("NetMonitor") ?? "NetMonitor", MessageBoxButton.OK, MessageBoxImage.Error);
                await RefreshSafe();
                return;
            }

            string resume =
                $"{report.analysed} IP analysée(s).\n\n" +
                $"Reclassées : {report.reclassified}\n" +
                $"Obsolètes : {report.obsolete.Count}\n" +
                $"Sévérité forcée, préservées : {report.manualOverrides}";

            if (report.obsolete.Count == 0)
            {
                Boite.Show(this, resume, "Réanalyse des blocages",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                await RefreshSafe();
                return;
            }

            // Liste volontairement bornée : au-delà, la boîte de dialogue
            // deviendrait illisible, et le tableau reste consultable.
            const int maxAffichees = 10;
            var lignes = report.obsolete
                .Take(maxAffichees)
                .Select(o => $"  • {o.ip}  ({o.severity}, {o.source})");

            string liste = string.Join("\n", lignes);
            if (report.obsolete.Count > maxAffichees)
                liste += $"\n  … et {report.obsolete.Count - maxAffichees} autre(s)";

            var confirm = Boite.Show(this, 
                resume + "\n\n" +
                (LanguageManager.Get("Ces blocages ne seraient plus décidés aujourd'hui, l'IP n'étant plus ") ?? "Ces blocages ne seraient plus décidés aujourd'hui, l'IP n'étant plus ") +
                (LanguageManager.Get("dans la blacklist et sa sévérité ne déclenchant plus de blocage :\n\n") ?? "dans la blacklist et sa sévérité ne déclenchant plus de blocage :\n\n") +
                liste + "\n\nLes débloquer ?",
                LanguageManager.Get("Réanalyse des blocages") ?? "Réanalyse des blocages",
                MessageBoxButton.YesNo, MessageBoxImage.Question);

            if (confirm != MessageBoxResult.Yes)
            {
                await RefreshSafe();
                return;
            }

            int debloquees = 0;
            foreach (var o in report.obsolete)
            {
                if (await NetMonitorIpcClient.UnblockIpAsync(o.ip)) debloquees++;
            }

            Boite.Show(this, 
                string.Format(LanguageManager.Get("{0} IP débloquée(s) sur {1}.") ?? "{0} IP débloquée(s) sur {1}.", debloquees, report.obsolete.Count),
                LanguageManager.Get("Réanalyse des blocages") ?? "Réanalyse des blocages", MessageBoxButton.OK, MessageBoxImage.Information);

            await RefreshSafe();
        }

        // ------------------------------------------------------------
        //  Bouton : tableau 3 (historique)
        // ------------------------------------------------------------
        private async void ClearHistory_Click(object sender, RoutedEventArgs e)
        {
            var confirm = Boite.Show(this, 
                (LanguageManager.Get("Effacer TOUT l'historique des intrusions ?\n\n") ?? "Effacer TOUT l'historique des intrusions ?\n\n") +
                LanguageManager.Get("Cette action est irréversible.") ?? "Cette action est irréversible.",
                LanguageManager.Get("Confirmation") ?? "Confirmation", MessageBoxButton.YesNo, MessageBoxImage.Warning);

            if (confirm != MessageBoxResult.Yes) return;

            await NetMonitorIpcClient.ClearAlertsAsync();
            await RefreshSafe();
        }

        // ------------------------------------------------------------
        //  Bouton : tableau 4 (audit)
        // ------------------------------------------------------------
        private async void ClearAudit_Click(object sender, RoutedEventArgs e)
        {
            var confirm = Boite.Show(this, 
                LanguageManager.Get("Vider l'historique des alertes ignorées (IP de confiance) ?") ?? "Vider l'historique des alertes ignorées (IP de confiance) ?",
                LanguageManager.Get("Confirmation") ?? "Confirmation", MessageBoxButton.YesNo, MessageBoxImage.Question);

            if (confirm != MessageBoxResult.Yes) return;

            await NetMonitorIpcClient.ClearAuditAsync();
            await RefreshSafe();
        }

        // ------------------------------------------------------------
        //  Extraction IP
        // ------------------------------------------------------------
        private static string? ExtractIpFromMessage(string message)
        {
            if (string.IsNullOrWhiteSpace(message)) return null;

            try
            {
                var parts = message.Split(' ');
                foreach (var p in parts)
                {
                    var clean = p.Trim(' ', ',', ';', ':', '(', ')', '[', ']');
                    if (System.Net.IPAddress.TryParse(clean, out _))
                        return clean;
                }
            }
            catch { }

            return null;
        }

        private async void RefreshWhitelist_Click(object sender, RoutedEventArgs e)
        {
            ReprendreAutoRefresh();
            await RefreshWhitelistAsync();
        }

        private async Task RefreshWhitelistAsync()
        {
            var entries = await NetMonitorIpcClient.GetWhitelistAsync();
            if (entries == null) return;

            string? selectedPath = (WhitelistGrid.SelectedItem as WhitelistEntryRow)?.Path;

            _whitelistEntries.Clear();
            foreach (var e in entries.OrderBy(x => x.Name).ThenBy(x => x.Path))
            {
                _whitelistEntries.Add(new WhitelistEntryRow
                {
                    Name = e.Name,
                    Path = e.Path,
                    Sha256 = e.Sha256,
                    Publisher = e.Publisher,
                    ConfianceParChemin = e.ConfianceParChemin,
                    Enabled = e.Enabled
                });
            }

            if (!string.IsNullOrEmpty(selectedPath))
            {
                foreach (var item in _whitelistEntries)
                {
                    if (item.Path == selectedPath) { WhitelistGrid.SelectedItem = item; break; }
                }
            }

            int active = entries.Count(x => x.Enabled);
            txtWhitelistSummary.Text = entries.Count == 0
                ? "Aucune entrée"
                : $"{entries.Count} entrée(s) dont {active} active(s)";
        }

        private async void RemoveWhitelistEntry_Click(object sender, RoutedEventArgs e)
        {
            if (WhitelistGrid.SelectedItem is not WhitelistEntryRow row)
            {
                Boite.Show(this, 
                    LanguageManager.Get("Sélectionnez d'abord une entrée dans la liste.") ?? "Sélectionnez d'abord une entrée dans la liste.",
                    LanguageManager.Get("NetMonitor") ?? "NetMonitor", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var confirm = Boite.Show(this, 
                (LanguageManager.Get("Retirer cette entrée de la liste blanche ?") ?? "Retirer cette entrée de la liste blanche ?") + "\n\n" + row.Path + "\n\n" +
                LanguageManager.Get("Le processus réapparaîtra dans « Processus en attente » au prochain événement réseau.") ?? "Le processus réapparaîtra dans « Processus en attente » au prochain événement réseau.",
                LanguageManager.Get("Confirmation") ?? "Confirmation", MessageBoxButton.YesNo, MessageBoxImage.Warning);

            if (confirm != MessageBoxResult.Yes) return;

            bool ok = await NetMonitorIpcClient.RemoveWhitelistEntryAsync(row.Path);
            if (!ok)
            {
                Boite.Show(this, LanguageManager.Get("Échec du retrait.") ?? "Échec du retrait.", "NetMonitor",
                    MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            await RefreshWhitelistAsync();
        }

        private async void WhitelistEnabled_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not CheckBox cb || cb.Tag is not WhitelistEntryRow row)
                return;

            bool newState = cb.IsChecked == true;
            bool ok = await NetMonitorIpcClient.ToggleWhitelistEntryAsync(row.Path, newState);

            if (!ok)
            {
                // Revert visuel
                cb.IsChecked = !newState;
                Boite.Show(this, 
                    LanguageManager.Get("Échec du changement d'état.") ?? "Échec du changement d'état.", "NetMonitor",
                    MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            row.Enabled = newState;
            await RefreshWhitelistAsync();
        }

        /// <summary>
        /// Vrai dès qu une saisie a eu lieu dans l onglet Réglages depuis le dernier
        /// enregistrement. Sert à prévenir avant de fermer.
        /// </summary>
        private bool _reglagesModifies;

        /// <summary>Faux pendant le remplissage des contrôles, qui n est pas une saisie.</summary>
        private bool _surveillerReglages;

        /// <summary>Vrai quand la fermeture est voulue par le programme, pas par l utilisateur.</summary>
        private bool _fermetureVoulue;

        /// <summary>
        /// Écoute les modifications de l onglet Réglages. Les événements de WPF sont
        /// routés : un seul branchement sur le conteneur suffit pour tous ses enfants,
        /// présents et à venir.
        /// </summary>
        private void SurveillerReglages()
        {
            ZoneReglages.AddHandler(TextBox.TextChangedEvent,
                new TextChangedEventHandler((_, _) => MarquerModifie()));

            ZoneReglages.AddHandler(System.Windows.Controls.Primitives.ToggleButton.CheckedEvent,
                new RoutedEventHandler((_, _) => MarquerModifie()));

            ZoneReglages.AddHandler(System.Windows.Controls.Primitives.ToggleButton.UncheckedEvent,
                new RoutedEventHandler((_, _) => MarquerModifie()));

            ZoneReglages.AddHandler(System.Windows.Controls.Primitives.Selector.SelectionChangedEvent,
                new SelectionChangedEventHandler((_, _) => MarquerModifie()));
        }

        private void MarquerModifie()
        {
            if (_surveillerReglages) _reglagesModifies = true;
        }

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            base.OnClosing(e);

            if (_fermetureVoulue || !_reglagesModifies) return;

            var choix = Boite.Show(this,
                Assembler(new[]
                {
                    "Des modifications ont été effectuées.",
                    "Veuillez sauvegarder avant de fermer. Voulez-vous tout de même fermer ?"
                }),
                LanguageManager.Get("Modifications non enregistrées") ?? "Modifications non enregistrées",
                MessageBoxButton.YesNo, MessageBoxImage.Warning);

            if (choix != MessageBoxResult.Yes)
                e.Cancel = true;
        }

        private async void LoadSettings()
        {
            // Le remplissage des contrôles ne doit pas passer pour une saisie.
            _surveillerReglages = false;

            try
            {
                var cfg = await NetMonitorIpcClient.GetConfig();
                if (cfg == null)
                {
                    // ═══════════════════════════════════════════════════════
                    //  Valeurs par défaut (cfg == null → pas de plantage)
                    // ═══════════════════════════════════════════════════════
                    GridIgnoredNetworks.ItemsSource = new List<PatternRow>
                    {
                        new() { Value = "127.0.0.0/8" },
                        new() { Value = "10.0.0.0/8" },
                        new() { Value = "172.16.0.0/12" },
                        new() { Value = "192.168.0.0/16" }
                    };

                    GridSafePatterns.ItemsSource = new List<PatternRow>
                    {
                        new() { Value = "microsoft.com" },
                        new() { Value = "google.com" },
                        new() { Value = "cloudflare.com" }
                    };

                    GridCriticalPatterns.ItemsSource  = new List<PatternRow>();
                    GridCrawlerPatterns.ItemsSource   = new List<PatternRow>();
                    GridWhitelistPatterns.ItemsSource = new List<PatternRow>();

                    GridScannerPatterns.ItemsSource = new List<PatternRow>
                    {
                        new() { Value = "shadowserver.org" },
                        new() { Value = "censys.io" },
                        new() { Value = "shodan.io" },
                        new() { Value = "onyphe.com" },
                        new() { Value = "binaryedge.io" },
                        new() { Value = "internet-measurement.com" },
                        new() { Value = "rapid7.com" },
                        new() { Value = "stretchoid.com" }
                    };

                    GridPortGuard.ItemsSource = new ObservableCollection<PortGuardRow>();

                    txtPortScanWindow.Text                  = "10";
                    txtPortScanThreshold.Text               = "20";
                    txtBeaconWindow.Text                    = "300";
                    txtBeaconHits.Text                      = "6";
                    txtBeaconJitter.Text                    = "5";
                    chkAutoBlock.IsChecked                  = false;
                    chkAutoBlockCritical.IsChecked          = true;
                    chkAutoBlockWarning.IsChecked           = true;
                    chkBlockKnownScanners.IsChecked            = false;
                    chkDisableFilters.IsChecked             = false;
                    txtBlacklistLevel.Text                  = "3";
                    lblBlacklistLastUpdate.Text             = LanguageManager.Get("Dernière MAJ : inconnue") ?? "Dernière MAJ : inconnue";
                    chkBlockBots.IsChecked                  = false;
                    chkBlockCrawlers.IsChecked              = true;
                    chkEmailDigest.IsChecked                = true;
                    txtEmailDigestMinutes.Text              = "120";
                    chkGoogleIpRange.IsChecked              = true;
                    txtGoogleIpRangeRefreshHours.Text       = "24";
                    chkMicrosoftIpRange.IsChecked           = true;
                    txtMicrosoftIpRangeRefreshHours.Text    = "24";                                     
                    chkAwsIpRange.IsChecked                 = true;
                    txtAwsIpRangeRefreshHours.Text          = "24";

                    chkWinDivert.IsChecked                  = true;
                    txtDriverConflicts.Text                 = "cod.exe";

                    return;
                }

                // ═══════════════════════════════════════════════════════════
                //  Chargement depuis cfg
                // ═══════════════════════════════════════════════════════════

                // Champs numériques / booléens
                txtPortScanWindow.Text                  = cfg.portScanWindowSeconds.ToString();
                txtPortScanThreshold.Text               = cfg.portScanThreshold.ToString();
                txtBeaconWindow.Text                    = cfg.beaconWindowSeconds.ToString();
                txtBeaconHits.Text                      = cfg.beaconMinHits.ToString();
                txtBeaconJitter.Text                    = Math.Round(cfg.beaconJitterTolerancePct * 100).ToString();
                chkAutoBlock.IsChecked                  = cfg.autoBlock;
                chkAutoBlockCritical.IsChecked          = cfg.autoBlockCritical;
                chkAutoBlockWarning.IsChecked           = cfg.autoBlockWarning;
                chkBlockKnownScanners.IsChecked            = cfg.blockKnownScanners;
                chkBlockBots.IsChecked                  = cfg.blockBots;
                chkBlockCrawlers.IsChecked              = cfg.blockCrawlers;
                chkEmailDigest.IsChecked                = cfg.emailDigestEnabled;
                txtEmailDigestMinutes.Text              = cfg.emailDigestIntervalMinutes.ToString();
                chkGoogleIpRange.IsChecked              = cfg.googleIpRangeEnabled;
                txtGoogleIpRangeRefreshHours.Text       = cfg.googleIpRangeRefreshHours.ToString();
                chkMicrosoftIpRange.IsChecked           = cfg.microsoftIpRangeEnabled;
                txtMicrosoftIpRangeRefreshHours.Text    = cfg.microsoftIpRangeRefreshHours.ToString();                
                _urlMicrosoft   = cfg.microsoftIpRangeUrl;
                _urlGoogleCommon  = string.IsNullOrWhiteSpace(cfg.googleIpRangeUrlCommon)  ? _urlGoogleCommon  : cfg.googleIpRangeUrlCommon;
                _urlGoogleSpecial = string.IsNullOrWhiteSpace(cfg.googleIpRangeUrlSpecial) ? _urlGoogleSpecial : cfg.googleIpRangeUrlSpecial;
                _urlGoogleUser    = string.IsNullOrWhiteSpace(cfg.googleIpRangeUrlUser)    ? _urlGoogleUser    : cfg.googleIpRangeUrlUser;
                _urlAws         = string.IsNullOrWhiteSpace(cfg.awsIpRangeUrl) ? _urlAws : cfg.awsIpRangeUrl;

                chkAwsIpRange.IsChecked                 = cfg.awsIpRangeEnabled;
                txtAwsIpRangeRefreshHours.Text          = cfg.awsIpRangeRefreshHours.ToString();
                chkDisableFilters.IsChecked             = cfg.disableFilters;
                txtBlacklistLevel.Text                  = cfg.blacklistLevel.ToString();

                if (cfg.blacklistLastUpdate != DateTime.MinValue)
                    lblBlacklistLastUpdate.Text = $"Dernière MAJ : {cfg.blacklistLastUpdate.ToLocalTime():dd/MM/yyyy HH:mm}";
                else
                    lblBlacklistLastUpdate.Text = LanguageManager.Get("Dernière MAJ : inconnue") ?? "Dernière MAJ : inconnue";

                // ═══════════════════════════════════════════════════════════
                //  Chargement des patterns dans les DataGrids
                // ═══════════════════════════════════════════════════════════

                GridIgnoredNetworks.ItemsSource = (cfg.ignoredNetworks ?? Array.Empty<string>())
                    .Select(x => new PatternRow { Value = x })
                    .ToList();

                GridSafePatterns.ItemsSource = (cfg.safePatterns ?? Array.Empty<string>())
                    .Select(x => new PatternRow { Value = x })
                    .ToList();

                GridCriticalPatterns.ItemsSource = (cfg.criticalPatterns ?? Array.Empty<string>())
                    .Select(x => new PatternRow { Value = x })
                    .ToList();

                GridScannerPatterns.ItemsSource = (cfg.scannerPatterns ?? Array.Empty<string>())
                    .Select(x => new PatternRow { Value = x })
                    .ToList();

                GridCrawlerPatterns.ItemsSource = (cfg.crawlerPatterns ?? Array.Empty<string>())
                    .Select(x => new PatternRow { Value = x })
                    .ToList();

                GridWhitelistPatterns.ItemsSource = (cfg.whitelistPatterns ?? Array.Empty<string>())
                    .Select(x => new PatternRow { Value = x })
                    .ToList();

                GridPortGuard.ItemsSource = new ObservableCollection<PortGuardRow>(
                    (cfg.portGuardRules ?? Array.Empty<PortGuardRuleDto>())
                        .Select(r => new PortGuardRow
                        {
                            PortText = r.port > 0 ? r.port.ToString() : "",
                            Hote     = r.hote ?? ""
                        }));

                // --- Pilote de capture ---
                chkWinDivert.IsChecked   = cfg.winDivertEnabled;
                txtDriverConflicts.Text  = string.Join(Environment.NewLine,
                    cfg.driverConflictProcesses ?? Array.Empty<string>());
            }
            catch (Exception ex)
            {
                CoreLog.Error($"LoadSettings : {ex.Message}");
            }
            finally
            {
                // Les contrôles sont remplis : à partir d ici, toute saisie compte.
                _reglagesModifies = false;
                _surveillerReglages = true;
            }
        }

        /// <summary>
        /// Commentaires d'en-tête pour les clés que l'interface peut être amenée à
        /// ajouter. Sans eux, une clé nouvelle atterrit en fin de fichier, collée au
        /// bloc voisin et sans explication.
        ///
        /// L'en-tête est posé sur la première clé du groupe, et seulement si celle-ci
        /// manque au fichier.
        /// </summary>
        private static readonly Dictionary<string, string[]> CommentairesSections =
            new(StringComparer.OrdinalIgnoreCase)
            {
                ["WinDivertEnabled"] = new[]
                {
                    "",
                    "# --- Pilote de capture (WinDivert) ---",
                    "# Desactive le pilote tant que ces executables tournent (anti-cheats)."
                },
                ["PortGuardRules"] = new[]
                {
                    "",
                    "# --- Protection des ports (pare-feu) ---",
                    "# port=domaine ou IP, separes par ; - vide = aucune regle."
                }
            };

        /// <summary>
        /// Fusionne les modifications dans le fichier de config existant.
        ///
        /// Comportement :
        ///   - Les clés présentes dans `updates` remplacent les lignes existantes
        ///   - Les clés absentes du fichier sont ajoutées à la fin
        ///   - Les autres lignes (commentaires, clés non touchées) sont préservées
        ///   - L'ordre des lignes existantes est respecté
        ///
        /// Permet à l'UI de ne pas connaître (ni écraser) les settings qu'elle n'affiche pas.
        /// </summary>
        private static void MergeConfigFile(string configPath, Dictionary<string, string> updates)
        {
            var lines = new List<string>();
            var keysWritten = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (File.Exists(configPath))
            {
                foreach (var line in File.ReadAllLines(configPath))
                {
                    string trimmed = line.TrimStart();

                    // Commentaire ou ligne vide → conserver tel quel
                    if (trimmed.Length == 0 || trimmed.StartsWith("#"))
                    {
                        lines.Add(line);
                        continue;
                    }

                    // Clé=valeur → chercher si on doit mettre à jour
                    int eq = line.IndexOf('=');
                    if (eq <= 0)
                    {
                        lines.Add(line);
                        continue;
                    }

                    string key = line.Substring(0, eq).Trim();

                    if (updates.TryGetValue(key, out var newValue))
                    {
                        lines.Add($"{key}={newValue}");
                        keysWritten.Add(key);
                    }
                    else
                    {
                        // Clé non touchée par l'UI → conserver
                        lines.Add(line);
                    }
                }
            }

            // Ajouter les clés qui n'existaient pas encore
            foreach (var kv in updates)
            {
                if (keysWritten.Contains(kv.Key)) continue;

                if (CommentairesSections.TryGetValue(kv.Key, out var entete))
                    lines.AddRange(entete);

                lines.Add($"{kv.Key}={kv.Value}");
            }

            File.WriteAllLines(configPath, lines);
        }

        private async void btnSaveSettings_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string configPath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                    "MCEMonitor", "NetMonitor.config");

                Directory.CreateDirectory(Path.GetDirectoryName(configPath)!);

                // ────────────────────────────────────────────────────────────
                //  Confirmation mode Debug
                // ────────────────────────────────────────────────────────────
                if (chkDisableFilters.IsChecked == true)
                {
                    var confirm = Boite.Show(this, 
                        (LanguageManager.Get("Vous êtes sur le point d'activer le mode Debug.\n\n") ?? "Vous êtes sur le point d'activer le mode Debug.\n\n") +
                        (LanguageManager.Get("Cela va DÉSACTIVER toutes les whitelists. Le système risque d'être inondé de fausses alertes.\n\n") ?? "Cela va DÉSACTIVER toutes les whitelists. Le système risque d'être inondé de fausses alertes.\n\n") +
                        LanguageManager.Get("Voulez-vous vraiment continuer ?") ?? "Voulez-vous vraiment continuer ?",
                        LanguageManager.Get("Confirmation mode Debug") ?? "Confirmation mode Debug",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Warning);

                    if (confirm != MessageBoxResult.Yes) return;
                }

                // ────────────────────────────────────────────────────────────
                //  Intervalle du bilan : un nombre de minutes, au moins une.
                //  Une saisie vide ou fantaisiste retomberait sinon sur la valeur
                //  par défaut, sans que rien ne le dise.
                // ────────────────────────────────────────────────────────────
                if (!int.TryParse(txtEmailDigestMinutes.Text.Trim(), out int digestMinutes)
                    || digestMinutes < 1)
                {
                    Boite.Show(this,
                        LanguageManager.Get("Intervalle du bilan : indiquez un nombre de minutes, au moins 1.")
                            ?? "Intervalle du bilan : indiquez un nombre de minutes, au moins 1.",
                        LanguageManager.Get("NetMonitor") ?? "NetMonitor",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                // ────────────────────────────────────────────────────────────
                //  Jitter : UI en % (0-100), fichier en fraction (0.0-1.0)
                // ────────────────────────────────────────────────────────────
                double jitterPct = 5;
                if (double.TryParse(txtBeaconJitter.Text, out double j)) jitterPct = j;

                // ────────────────────────────────────────────────────────────
                //  Récupération des patterns depuis les DataGrids
                // ────────────────────────────────────────────────────────────
                var ignoredNetworks   = GetPatternsFromGrid(GridIgnoredNetworks);
                var safePatterns      = GetPatternsFromGrid(GridSafePatterns);
                var criticalPatterns  = GetPatternsFromGrid(GridCriticalPatterns);
                var scannerPatterns   = GetPatternsFromGrid(GridScannerPatterns);
                var crawlerPatterns   = GetPatternsFromGrid(GridCrawlerPatterns);
                var whitelistPatterns = GetPatternsFromGrid(GridWhitelistPatterns);

                // Protection des ports : une ligne invalide bloque l'enregistrement
                // plutôt que de passer sous silence un port resté ouvert.
                GridPortGuard.CommitEdit(DataGridEditingUnit.Cell, true);
                GridPortGuard.CommitEdit(DataGridEditingUnit.Row, true);

                if (!TryLirePortGuard(GridPortGuard, out string portGuardValeur, out string portGuardErreur))
                {
                    Boite.Show(this, portGuardErreur,
                        LanguageManager.Get("NetMonitor") ?? "NetMonitor",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                // ────────────────────────────────────────────────────────────
                //  Dictionnaire des modifications (uniquement ce que l'UI affiche)
                //  ➜ Tous les settings non listés ici seront PRÉSERVÉS tels quels
                //    (GeoIpEnabled, GeoIpProvider, ReverseDnsEnabled, EnableProcessTrust,
                //     SeverityVersion, SuspiciousRemotePorts,
                //     IgnoredRemotePorts, BlacklistLastUpdate…)
                // ────────────────────────────────────────────────────────────
                var updates = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    // --- Scan de ports ---
                    ["PortScanWindowSeconds"] = txtPortScanWindow.Text.Trim(),
                    ["PortScanThreshold"]     = txtPortScanThreshold.Text.Trim(),

                    // --- Beaconing ---
                    ["BeaconWindowSeconds"]         = txtBeaconWindow.Text.Trim(),
                    ["BeaconMinHits"]               = txtBeaconHits.Text.Trim(),
                    ["BeaconJitterTolerancePct"]    = (jitterPct / 100.0).ToString(System.Globalization.CultureInfo.InvariantCulture),

                    // --- Blocage automatique ---
                    ["AutoBlock"]         = (chkAutoBlock.IsChecked == true).ToString().ToLower(),
                    ["AutoBlockCritical"] = (chkAutoBlockCritical.IsChecked == true).ToString().ToLower(),
                    ["AutoBlockWarning"]  = (chkAutoBlockWarning.IsChecked == true).ToString().ToLower(),
                    ["BlockKnownScanners"] = (chkBlockKnownScanners.IsChecked == true).ToString().ToLower(),

                    // --- Robots d'exploration ---
                    ["GoogleIpRangeEnabled"]      = (chkGoogleIpRange.IsChecked == true).ToString().ToLower(),
                    ["GoogleIpRangeRefreshHours"] = txtGoogleIpRangeRefreshHours.Text.Trim(),
                    ["AwsIpRangeEnabled"]         = (chkAwsIpRange.IsChecked == true).ToString().ToLower(),
                    ["AwsIpRangeRefreshHours"]    = txtAwsIpRangeRefreshHours.Text.Trim(),
                    ["MicrosoftIpRangeUrl"]       = _urlMicrosoft,
                    ["GoogleIpRangeUrlCommon"]    = _urlGoogleCommon,
                    ["GoogleIpRangeUrlSpecial"]   = _urlGoogleSpecial,
                    ["GoogleIpRangeUrlUser"]      = _urlGoogleUser,
                    ["AwsIpRangeUrl"]             = _urlAws,
                    ["BlockBots"]                 = (chkBlockBots.IsChecked == true).ToString().ToLower(),
                    ["BlockCrawlers"]             = (chkBlockCrawlers.IsChecked == true).ToString().ToLower(),

                    // --- Bilan par e-mail ---
                    ["EmailDigestEnabled"]         = (chkEmailDigest.IsChecked == true).ToString().ToLower(),
                    ["EmailDigestIntervalMinutes"] = txtEmailDigestMinutes.Text.Trim(),

                    // --- Filtres Microsoft ---
                    ["MicrosoftIpRangeEnabled"]      = (chkMicrosoftIpRange.IsChecked == true).ToString().ToLower(),
                    ["MicrosoftIpRangeRefreshHours"] = txtMicrosoftIpRangeRefreshHours.Text.Trim(),

                    // --- Pilote de capture ---
                    // La liste est saisie une entrée par ligne ; le fichier attend une
                    // liste séparée par des virgules.
                    ["WinDivertEnabled"] = (chkWinDivert.IsChecked == true).ToString().ToLower(),
                    ["DriverConflictProcesses"] = string.Join(",",
                        txtDriverConflicts.Text
                            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                            .Select(x => x.Trim())
                            .Where(x => x.Length > 0)),

                    // --- Filtres réseau ---
                    ["IgnoredNetworks"] = string.Join(",", ignoredNetworks),
                    ["DisableFilters"]  = (chkDisableFilters.IsChecked == true).ToString().ToLower(),

                    // --- Classification des IPs ---
                    ["SafePatterns"]      = string.Join(",", safePatterns),
                    ["CriticalPatterns"]  = string.Join(",", criticalPatterns),
                    ["ScannerPatterns"]   = string.Join(",", scannerPatterns),
                    ["CrawlerPatterns"]   = string.Join(",", crawlerPatterns),
                    ["WhitelistPatterns"] = string.Join(",", whitelistPatterns),

                    // --- Threat Intelligence ---
                    ["BlacklistLevel"] = txtBlacklistLevel.Text.Trim(),
                    // ⚠ BlacklistLastUpdate volontairement ABSENT :
                    //   - l'UI ne le modifie pas manuellement
                    //   - sa valeur actuelle dans le fichier est préservée par MergeConfigFile
                    //   (évite le sous-bug de réinitialisation si le label affiche "inconnue")

                    // --- Recherche d'IP (préservé par défaut via merge, mais on le renvoie au cas où) ---
                    ["IpLookupUrl"] = LoadIpLookupUrl(),

                    // --- Protection des ports ---
                    ["PortGuardRules"] = portGuardValeur,
                };

                // ────────────────────────────────────────────────────────────
                //  Fusion + écriture
                // ────────────────────────────────────────────────────────────
                MergeConfigFile(configPath, updates);

                var fi = new FileInfo(configPath);
                _lastConfigWriteTime = fi.LastWriteTime;
                _lastConfigSize      = fi.Length;

                bool reloaded = await NetMonitorIpcClient.ReloadConfigAsync();

                // Ce qui est à l écran est désormais à l abri : plus rien à signaler
                // à la fermeture.
                _reglagesModifies = false;

                Boite.Show(this, 
                    reloaded
                        ? "Réglages NetMonitor enregistrés.\n\n" +
                          (LanguageManager.Get("Appliqués à chaud : seuils, patterns, réseaux ignorés, plages IP, ") ?? "Appliqués à chaud : seuils, patterns, réseaux ignorés, plages IP, ") +
                          (LanguageManager.Get("GeoIP et blocage automatique.\n") ?? "GeoIP et blocage automatique.\n") +
                          (LanguageManager.Get("La surveillance des processus de confiance, elle, demande un ") ?? "La surveillance des processus de confiance, elle, demande un ") +
                          LanguageManager.Get("redémarrage du service.") ?? "redémarrage du service."
                        : "Réglages enregistrés, mais le service n'a pas pu être notifié.\nRedémarrez-le pour appliquer.",
                    LanguageManager.Get("NetMonitor") ?? "NetMonitor", MessageBoxButton.OK,
                    reloaded ? MessageBoxImage.Information : MessageBoxImage.Warning);
            }
            catch (Exception ex)
            {
                Boite.Show(this, (LanguageManager.Get("Erreur :") ?? "Erreur :") + " " + ex.Message);
            }
        }

        private async void RefreshBlockedRetries_Click(object sender, RoutedEventArgs e)
        {
            ReprendreAutoRefresh();
            await RefreshSafe();
        }

        private async void ClearBlockedRetries_Click(object sender, RoutedEventArgs e)
        {
            var confirm = Boite.Show(this, 
                (LanguageManager.Get("Vider la liste des tentatives sur IP bloquée ?\n\n") ?? "Vider la liste des tentatives sur IP bloquée ?\n\n") +
                LanguageManager.Get("Les IP resteront bloquées dans le pare-feu. Seuls les compteurs sont effacés.") ?? "Les IP resteront bloquées dans le pare-feu. Seuls les compteurs sont effacés.",
                LanguageManager.Get("Confirmation") ?? "Confirmation", MessageBoxButton.YesNo, MessageBoxImage.Question);

            if (confirm != MessageBoxResult.Yes) return;

            await NetMonitorIpcClient.ClearBlockedIpRetriesAsync();
            await RefreshSafe();
        }

        private void CheckConfigFileChanged()
        {
            try
            {
                string configPath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                    "MCEMonitor", "NetMonitor.config");

                if (!File.Exists(configPath)) return;

                var fi = new FileInfo(configPath);
                if (fi.LastWriteTime == _lastConfigWriteTime && fi.Length == _lastConfigSize) return;

                _lastConfigWriteTime = fi.LastWriteTime;
                _lastConfigSize = fi.Length;

                LoadSettings();
            }
            catch { }
        }

        private void ChkDisableFilters_Checked(object sender, RoutedEventArgs e)
        {
            lblDisableFiltersWarning.Visibility = Visibility.Visible;
        }

        private void ChkDisableFilters_Unchecked(object sender, RoutedEventArgs e)
        {
            lblDisableFiltersWarning.Visibility = Visibility.Collapsed;
        }

        // ------------------------------------------------------------
        //  Serveur Web
        // ------------------------------------------------------------
        private async Task LoadWebConfig()
        {
            for (int attempt = 1; attempt <= 3; attempt++)
            {
                try
                {
                    _loadingWebConfig = true;

                    var status = await NetMonitorIpcClient.GetWebStatus();
                    if (status == null)
                    {
                        if (attempt < 3)
                        {
                            await Task.Delay(500);
                            continue;
                        }
                        return;
                    }

                    ToggleWeb.IsChecked = status.enabled;
                    txtWebPort.Text = status.port.ToString();
                    _portApplique = status.port;
                    txtWebLogin.Text = status.username;
                    txtWebPassword.Password = status.password ?? "";
                    txtWebPasswordVisible.Text = status.password ?? "";

                    // Charge l'état OTP depuis NetMonitor.web.config
                    _loadingOtpConfig = true;
                    try
                    {
                        string configPath = Path.Combine(
                            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                            "MCEMonitor", "NetMonitor.web.config");

                        bool otpEnabled = false;
                        if (File.Exists(configPath))
                        {
                            foreach (var line in File.ReadAllLines(configPath))
                            {
                                if (line.TrimStart().StartsWith("OtpEnabled=", StringComparison.OrdinalIgnoreCase))
                                {
                                    otpEnabled = line.Split('=', 2)[1].Trim().ToLower() == "true";
                                    break;
                                }
                            }
                        }
                        ToggleOtp.IsChecked = otpEnabled;
                    }
                    finally { _loadingOtpConfig = false; }

                    return;   // ✅ Succès → on sort
                }
                catch { }
                finally { _loadingWebConfig = false; }
            }
        }

        private async void ToggleWeb_Checked(object sender, RoutedEventArgs e)
        {
            if (_loadingWebConfig) return;
            await ApplyWebConfig();
        }

        private async void ToggleWeb_Unchecked(object sender, RoutedEventArgs e)
        {
            if (_loadingWebConfig) return;
            await ApplyWebConfig();
        }

        private async void btnApplyWeb_Click(object sender, RoutedEventArgs e)
        {
            bool ok = await ApplyWebConfig();

            if (ok)
            {
                Boite.Show(this, 
                    LanguageManager.Get("Paramètres Web mis à jour.") ?? "Paramètres Web mis à jour.",
                    "OK",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);

                await LoadWebConfig();
            }
        }

        /// <summary>Port actuellement appliqué : le tester provoquerait un faux positif.</summary>
        private int _portApplique;

        /// <summary>
        /// Vrai si le port est libre sur cette machine. On essaie de s y attacher :
        /// un échec signifie qu un autre programme l occupe déjà.
        /// </summary>
        private static bool PortLibre(int port)
        {
            try
            {
                var ecouteur = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Any, port);
                ecouteur.Start();
                ecouteur.Stop();
                return true;
            }
            catch (System.Net.Sockets.SocketException)
            {
                return false;
            }
        }

/// <summary>
        /// Premier port libre de la plage du module. Le port déjà appliqué est écarté :
        /// c est celui du module, il serait toujours vu comme occupé.
        /// </summary>
        private int PremierPortLibre()
        {
            for (int p = PortWebMin; p <= PortWebMax; p++)
            {
                if (p == _portApplique) continue;
                if (PortLibre(p)) return p;
            }

            return 0;
        }

        private async Task<bool> ApplyWebConfig()
        {
            try
            {
                if (!int.TryParse(txtWebPort.Text, out int port) || port < PortWebMin || port > PortWebMax)
                {
                    Boite.Show(this,
                        string.Format(LanguageManager.Get("Port invalide : entier entre {0} et {1}.")
                                      ?? "Port invalide : entier entre {0} et {1}.", PortWebMin, PortWebMax),
                        "Erreur",
                        MessageBoxButton.OK, MessageBoxImage.Error);
                    return false;
                }

                // Un port déjà pris sur cette machine donnerait deux pages se disputant
                // la même adresse : on propose le premier port libre de la plage.
                if (port != _portApplique && !PortLibre(port))
                {
                    int libre = PremierPortLibre();

                    if (libre == 0)
                    {
                        Boite.Show(this,
                            string.Format(LanguageManager.Get("Aucun port libre entre {0} et {1}.")
                                          ?? "Aucun port libre entre {0} et {1}.", PortWebMin, PortWebMax),
                            LanguageManager.Get("Erreur") ?? "Erreur",
                            MessageBoxButton.OK, MessageBoxImage.Error);
                        return false;
                    }

                    var choix = Boite.Show(this,
                        string.Format(LanguageManager.Get("Le port {0} est déjà utilisé. Utiliser le port {1} ?")
                                      ?? "Le port {0} est déjà utilisé. Utiliser le port {1} ?", port, libre),
                        LanguageManager.Get("Port occupé") ?? "Port occupé",
                        MessageBoxButton.YesNo, MessageBoxImage.Warning);

                    if (choix != MessageBoxResult.Yes) return false;

                    port = libre;
                    txtWebPort.Text = libre.ToString();
                }

                string login = txtWebLogin.Text.Trim();
                string pass = txtWebPassword.Visibility == Visibility.Visible
                    ? txtWebPassword.Password
                    : txtWebPasswordVisible.Text;

                bool enabled = ToggleWeb.IsChecked == true;

                bool applique = await NetMonitorIpcClient.SetWebConfig(enabled, port, login, pass);

                // Le service écoute désormais sur ce port : le tester plus tard
                // donnerait un faux positif.
                if (applique) _portApplique = port;

                return applique;
            }
            catch (Exception ex)
            {
                Boite.Show(this, (LanguageManager.Get("Erreur :") ?? "Erreur :") + " " + ex.Message);
                return false;
            }
        }

        private void btnShowWebPassword_Click(object sender, RoutedEventArgs e)
        {
            if (txtWebPassword.Visibility == Visibility.Visible)
            {
                txtWebPasswordVisible.Text = txtWebPassword.Password;
                txtWebPassword.Visibility = Visibility.Collapsed;
                txtWebPasswordVisible.Visibility = Visibility.Visible;
                imgWebEye.Text = "🙈";
            }
            else
            {
                txtWebPassword.Password = txtWebPasswordVisible.Text;
                txtWebPasswordVisible.Visibility = Visibility.Collapsed;
                txtWebPassword.Visibility = Visibility.Visible;
                imgWebEye.Text = "👁";
            }
        }

        private void btnOpenWeb_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (!int.TryParse(txtWebPort.Text, out int port)) return;

                Process.Start(new ProcessStartInfo
                {
                    FileName = $"http://localhost:{port}/",
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                Boite.Show(this, (LanguageManager.Get("Impossible d'ouvrir le navigateur :") ?? "Impossible d'ouvrir le navigateur :") + " " + ex.Message);
            }
        }

        private void OpenLogs_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string logFolder = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                    LanguageManager.Get("MCEMonitor") ?? "MCEMonitor", "Logs");

                if (!Directory.Exists(logFolder)) Directory.CreateDirectory(logFolder);
                Process.Start("explorer.exe", logFolder);
            }
            catch (Exception ex) { Boite.Show(this, (LanguageManager.Get("Impossible d'ouvrir le dossier Logs.") ?? "Impossible d'ouvrir le dossier Logs.") + "\n" + ex.Message); }
        }

        private async void ExportPdf_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                // Choix des tableaux avant tout appel au service : inutile de
                // générer un rapport complet pour n en garder qu une partie.
                var choix = new ExportPdfWindow { Owner = this };
                if (choix.ShowDialog() != true) return;

                // La carte ne peut pas passer par le canal IPC, qui lit un seul bloc de
                // 4096 octets : l'interface la dépose en PNG, le service la lira puis
                // l'effacera. Une carte manquante n'empêche pas le rapport de se faire.
                if (choix.Sections.Contains("Map"))
                    await DeposerCarteAsync();

                string? base64 = await NetMonitorIpcClient.ExportPdfAsync(string.Join(",", choix.Sections));
                if (string.IsNullOrEmpty(base64))
                {
                    Boite.Show(this, LanguageManager.Get("Erreur lors de la génération du PDF.") ?? "Erreur lors de la génération du PDF.", "NetMonitor", MessageBoxButton.OK, MessageBoxImage.Error);
                    return;
                }

                byte[] pdfBytes = Convert.FromBase64String(base64);

                var sfd = new Microsoft.Win32.SaveFileDialog
                {
                    FileName = $"NetMonitor_Report_{DateTime.Now:yyyyMMdd_HHmmss}.pdf",
                    Filter = "Fichier PDF (*.pdf)|*.pdf",
                    Title = "Enregistrer le rapport PDF"
                };

                if (sfd.ShowDialog() == true)
                {
                    File.WriteAllBytes(sfd.FileName, pdfBytes);
                    Boite.Show(this, LanguageManager.Get("Rapport PDF enregistré avec succès.") ?? "Rapport PDF enregistré avec succès.", "NetMonitor", MessageBoxButton.OK, MessageBoxImage.Information);
                }
            }
            catch (Exception ex)
            {
                Boite.Show(this, (LanguageManager.Get("Erreur :") ?? "Erreur :") + " " + ex.Message);
            }
        }

        /// <summary>
        /// Dépose la carte en cours en PNG pour le rapport PDF.
        ///
        /// Le panneau est créé pour l'occasion, hors de l'arbre visuel : WPF ne
        /// construit le contenu d'un onglet qu'au premier affichage, si bien que
        /// MapActivePanel vaut null tant que l'onglet Statistiques n'a pas été
        /// ouvert. Un panneau dédié rend l'export indépendant de ce que
        /// l'utilisateur a visité, et sans changer d'onglet sous ses yeux.
        /// </summary>
        private async Task DeposerCarteAsync()
        {
            try
            {
                var panneau = new Controls.CountriesMapPanel();

                // La carte du rapport porte sur toutes les alertes, pas sur les seules
                // actives : elle suit ainsi les autres graphiques de la page.
                if (_lastStats != null)
                {
                    panneau.Update(new StatsBlockDto
                    {
                        AlertsByCountryCode = _lastStats.AlertsByCountryCode,
                        TopCountries = _lastStats.TopCountries
                    }, "active");
                }

                byte[]? png = panneau.RendrePng();
                if (png == null || png.Length == 0) return;

                string dossier = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                    "MCEMonitor", "NetMonitor");

                Directory.CreateDirectory(dossier);
                await File.WriteAllBytesAsync(Path.Combine(dossier, "pdf_map.png"), png);
            }
            catch (Exception ex)
            {
                // La carte est un supplément : son échec ne doit pas empêcher
                // la génération du rapport.
                System.Diagnostics.Debug.WriteLine("[PDF] Dépôt de la carte : " + ex.Message);
            }
        }

        // ------------------------------------------------------------
        //  Lookup IP : ouvre AbuseIPDB
        // ------------------------------------------------------------
        private void LookupIp_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button btn) return;
            string? ip = btn.Tag as string;
            if (string.IsNullOrWhiteSpace(ip)) return;

            try
            {
                string template = LoadIpLookupUrl();
                string url = template.Replace("{ip}", Uri.EscapeDataString(ip));

                Process.Start(new ProcessStartInfo
                {
                    FileName = url,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                Boite.Show(this, (LanguageManager.Get("Impossible d'ouvrir le navigateur :") ?? "Impossible d'ouvrir le navigateur :") + " " + ex.Message,
                    LanguageManager.Get("Erreur") ?? "Erreur", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        /// <summary>
        /// Le bouton « + » : ouvre la fiche complète de l'IP.
        /// Le service rassemble tout ce qu'il sait (blocage, tentatives,
        /// historique, géoloc, listes) et la fenêtre le met en page.
        /// </summary>
        private async void DetailsIp_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button btn) return;
            string? ip = btn.Tag as string;
            if (string.IsNullOrWhiteSpace(ip)) return;

            try
            {
                var details = await NetMonitorIpcClient.GetIpDetailsAsync(ip);

                if (details == null)
                {
                    Boite.Show(this,
                        LanguageManager.Get("Aucun détail disponible pour cette adresse.")
                            ?? "Aucun détail disponible pour cette adresse.",
                        LanguageManager.Get("NetMonitor") ?? "NetMonitor",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                new FenetreDetailsIp(details) { Owner = this }.ShowDialog();
            }
            catch (Exception ex)
            {
                Boite.Show(this, (LanguageManager.Get("Erreur :") ?? "Erreur :") + " " + ex.Message,
                    LanguageManager.Get("Erreur") ?? "Erreur", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void LookupProcess_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button btn) return;
            string? url = btn.Tag as string;
            if (string.IsNullOrWhiteSpace(url)) return;

            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = url,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                Boite.Show(this, (LanguageManager.Get("Impossible d'ouvrir le navigateur :") ?? "Impossible d'ouvrir le navigateur :") + " " + ex.Message,
                    LanguageManager.Get("Erreur") ?? "Erreur", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private static string LoadIpLookupUrl()
        {
            const string fallback = "https://www.abuseipdb.com/check/{ip}";
            try
            {
                string configPath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                    "MCEMonitor", "NetMonitor.config");

                if (!File.Exists(configPath)) return fallback;

                foreach (var line in File.ReadAllLines(configPath))
                {
                    if (line.StartsWith("IpLookupUrl=", StringComparison.OrdinalIgnoreCase))
                    {
                        string val = line.Substring("IpLookupUrl=".Length).Trim();
                        if (!string.IsNullOrWhiteSpace(val)) return val;
                    }
                }
            }
            catch { }
            return fallback;
        }

        // ------------------------------------------------------------
        //  Statistiques
        // ------------------------------------------------------------
        private async void RefreshStats_Click(object sender, RoutedEventArgs e)
        {
            ReprendreAutoRefresh();
            await RefreshStatsAsync();
        }

        private async Task RefreshStatsAsync()
        {
            try
            {
                txtStatsLastUpdateActivity.Text = LanguageManager.Get("Chargement...") ?? "Chargement...";
                txtStatsLastUpdateGlobal.Text   = LanguageManager.Get("Chargement...") ?? "Chargement...";

                var stats = await NetMonitorIpcClient.GetStatsAsync();
                if (stats == null)
                {
                    txtStatsLastUpdateActivity.Text = LanguageManager.Get("Service non joignable") ?? "Service non joignable";
                    txtStatsLastUpdateGlobal.Text   = LanguageManager.Get("Service non joignable") ?? "Service non joignable";
                    return;
                }

                // ═══════════════════════════════════════════════════════════════
                //  Adapte les titres/labels de la section 1 selon le mode
                // ═══════════════════════════════════════════════════════════════
                if (stats.AutoBlockMode)
                {
                    txtStatsActiveSectionTitle.Text         = LanguageManager.Get("IPs bloquées (24h)") ?? "IPs bloquées (24h)";
                    txtStatsActiveTotalLabel.Text           = LanguageManager.Get("IPs bloquées 24h") ?? "IPs bloquées 24h";
                    txtStatsActiveIpsLabel.Text             = LanguageManager.Get("IPs distinctes") ?? "IPs distinctes";
                    txtStatsActiveCountriesLabel.Text       = LanguageManager.Get("Pays distincts") ?? "Pays distincts";
                    txtStatsActiveMapTitle.Text             = LanguageManager.Get("Carte des IPs bloquées (24h)") ?? "Carte des IPs bloquées (24h)";
                    txtStatsActiveTopIspsTitle.Text         = LanguageManager.Get("Top FAI par pays (24h)") ?? "Top FAI par pays (24h)";        
                    txtStatsActiveIspsCountHeader.Header    = LanguageManager.Get("IPs bloquées") ?? "IPs bloquées";                 
                    txtStatsActiveCountriesTitle.Text       = LanguageManager.Get("Répartition par pays (24h)") ?? "Répartition par pays (24h)";
                    txtStatsActiveDetectorsTitle.Text       = LanguageManager.Get("Répartition par détecteur (24h)") ?? "Répartition par détecteur (24h)";
                }
                else
                {
                    txtStatsActiveSectionTitle.Text         = LanguageManager.Get("En attente de traitement") ?? "En attente de traitement";
                    txtStatsActiveTotalLabel.Text           = LanguageManager.Get("Alertes actives") ?? "Alertes actives";
                    txtStatsActiveIpsLabel.Text             = LanguageManager.Get("IPs actives") ?? "IPs actives";
                    txtStatsActiveCountriesLabel.Text       = LanguageManager.Get("Pays actives") ?? "Pays actives";
                    txtStatsActiveMapTitle.Text             = LanguageManager.Get("Carte des IPs actives") ?? "Carte des IPs actives";
                    txtStatsActiveTopIspsTitle.Text         = LanguageManager.Get("Top FAI par pays") ?? "Top FAI par pays";              
                    txtStatsActiveIspsCountHeader.Header    = LanguageManager.Get("Alertes") ?? "Alertes";                       
                    txtStatsActiveCountriesTitle.Text       = LanguageManager.Get("Répartition par pays (actives)") ?? "Répartition par pays (actives)";
                    txtStatsActiveDetectorsTitle.Text       = LanguageManager.Get("Répartition par détecteur (actives)") ?? "Répartition par détecteur (actives)";
                }

                // ═══════════════════════════════════════════════════════
                //  SECTION 1 : EN COURS D'ANALYSE (actives)
                // ═══════════════════════════════════════════════════════
                txtStatsActiveTotal.Text       = stats.Active.TotalAlerts.ToString();
                txtStatsActiveIps.Text         = stats.Active.DistinctIps.ToString();
                txtStatsActiveCountries.Text   = stats.Active.DistinctCountries.ToString();

                string worstActive = (stats.Active.WorstSeverity ?? "ok").ToLowerInvariant();
                txtStatsActiveWorst.Text = worstActive switch
                {
                    "critical" => "CRITIQUE",
                    "warning"  => "ALERTE",
                    _          => "OK"
                };
                txtStatsActiveWorst.Foreground = worstActive switch
                {
                    "critical" => new SolidColorBrush(Color.FromRgb(0xFF, 0x63, 0x47)),
                    "warning"  => new SolidColorBrush(Color.FromRgb(0xFF, 0xB9, 0x00)),
                    _          => new SolidColorBrush(Color.FromRgb(0x6C, 0xCB, 0x5F))
                };

                txtActiveSummary.Text = $"{stats.Active.TotalAlerts} alertes · " +
                                        $"{stats.Active.DistinctIps} IPs · " +
                                        $"{stats.Active.DistinctCountries} pays";

                _statsActiveIsps.Clear();
                foreach (var isp in stats.Active.TopIsps)
                {
                    _statsActiveIsps.Add(new StatsIspRow
                    {
                        Isp = string.IsNullOrWhiteSpace(isp.Isp) ? "-" : isp.Isp,
                        CountryDisplay = BuildCountryDisplay(isp.Country, isp.CountryCode),
                        Count = isp.Count
                    });
                }

                _statsActiveCountries.Clear();
                foreach (var c in stats.Active.TopCountries)
                {
                    _statsActiveCountries.Add(new StatsCountryRow
                    {
                        CountryDisplay = BuildCountryDisplay(c.Country, c.CountryCode),
                        Count = c.Count,
                        DistinctIps = c.DistinctIps
                    });
                }

                _statsActiveDetectors.Clear();
                foreach (var d in stats.Active.TopDetectors)
                    _statsActiveDetectors.Add(new StatsDetectorRow { Detector = d.Detector, Count = d.Count });

                // ═══════════════════════════════════════════════════════
                //  SECTION 2 : HISTORIQUE ET BLOCAGES
                // ═══════════════════════════════════════════════════════
                txtStatsTotalAlerts.Text       = stats.TotalAlerts.ToString();
                txtStatsDistinctIps.Text       = stats.DistinctIps.ToString();
                txtStatsDistinctCountries.Text = stats.DistinctCountries.ToString();

                string worst = (stats.WorstSeverity ?? "ok").ToLowerInvariant();
                txtStatsWorstSeverity.Text = worst switch
                {
                    "critical" => "CRITIQUE",
                    "warning"  => "ALERTE",
                    _          => "OK"
                };
                txtStatsWorstSeverity.Foreground = worst switch
                {
                    "critical" => new SolidColorBrush(Color.FromRgb(0xFF, 0x63, 0x47)),
                    "warning"  => new SolidColorBrush(Color.FromRgb(0xFF, 0xB9, 0x00)),
                    _          => new SolidColorBrush(Color.FromRgb(0x6C, 0xCB, 0x5F))
                };

                txtBlockedSummary.Text = $"{stats.Blocked.TotalAlerts} IPs · " +
                                         $"{stats.Blocked.DistinctCountries} pays";

                _statsBlockedIsps.Clear();
                foreach (var isp in stats.Blocked.TopIsps)
                {
                    _statsBlockedIsps.Add(new StatsIspRow
                    {
                        Isp = string.IsNullOrWhiteSpace(isp.Isp) ? "-" : isp.Isp,
                        CountryDisplay = BuildCountryDisplay(isp.Country, isp.CountryCode),
                        Count = isp.Count
                    });
                }

                _statsBlockedCountries.Clear();
                foreach (var c in stats.Blocked.TopCountries)
                {
                    _statsBlockedCountries.Add(new StatsCountryRow
                    {
                        CountryDisplay = BuildCountryDisplay(c.Country, c.CountryCode),
                        Count = c.Count,
                        DistinctIps = c.DistinctIps
                    });
                }

                _statsBlockedDetectors.Clear();
                foreach (var d in stats.Blocked.TopDetectors)
                    _statsBlockedDetectors.Add(new StatsDetectorRow { Detector = d.Detector, Count = d.Count });

                // --- Top processus (historique complet) ---
                _statsTopProcesses.Clear();
                foreach (var p in stats.TopProcesses)
                    _statsTopProcesses.Add(new StatsProcessRow { ProcessName = p.ProcessName, Count = p.Count });

                // --- Activité par période (multi-granularités) ---
                _lastStats = stats;
                ApplyGranularity();

                // --- Distribution par sévérité ---
                _statsSeverityDistribution.Clear();
                foreach (var s in stats.SeverityDistribution.OrderByDescending(x => x.Count))
                    _statsSeverityDistribution.Add(new StatsSeverityRow
                    {
                        Severity = s.Severity,
                        Count = s.Count
                    });

                string lastUpdateText = $"Dernière mise à jour : {stats.GeneratedAt.ToLocalTime():HH:mm:ss}";
                txtStatsLastUpdateActivity.Text = lastUpdateText;
                txtStatsLastUpdateGlobal.Text   = lastUpdateText;
                // Mise à jour des cartes Mapsui
                MapActivePanel?.Update(stats.Active,  "active");
                MapBlockedPanel?.Update(stats.Blocked, "blocked");                
                // Mise à jour des graphiques LiveCharts2
                ChartsPanel?.Update(stats);                
            }
            catch (Exception ex)
            {
                string errText = (LanguageManager.Get("Erreur :") ?? "Erreur :") + " " + ex.Message;
                txtStatsLastUpdateActivity.Text = errText;
                txtStatsLastUpdateGlobal.Text   = errText;
            }
        }

        private static string BuildCountryDisplay(string? country, string? code)
        {
            if (string.IsNullOrWhiteSpace(country)) return "-";
            if (string.IsNullOrWhiteSpace(code)) return country;
            return $"{country} ({code})";
        }

        // ═══════════════════════════════════════════════════════════════
        //  Granularité temporelle
        // ═══════════════════════════════════════════════════════════════
        private void ApplyGranularity()
        {
            if (_lastStats is null) return;

            if (!_lastStats.ActivityByGranularity.TryGetValue(_currentGranularity, out var buckets))
                buckets = new List<TimeBucketDto>();

            _statsActivityBuckets.Clear();
            foreach (var b in buckets)
                _statsActivityBuckets.Add(new StatsBucketRow
                {
                    BucketStart   = b.BucketStart,
                    Label         = b.Label,
                    Count         = b.Count,
                    CriticalCount = b.CriticalCount
                });

            // Résumé textuel
            int totalFromBuckets = buckets.Sum(x => x.Count);
            txtActivityPeriodSummary.Text = buckets.Count == 0
                ? "aucune activité"
                : $"{buckets.Count} période(s) · {totalFromBuckets} alerte(s)";

            // Titre dynamique
            txtActivityPeriodTitle.Text = _currentGranularity switch
            {
                TimeGranularity.Hour  => "Activité par heure",
                TimeGranularity.Day   => "Activité par jour",
                TimeGranularity.Week  => "Activité par semaine",
                TimeGranularity.Month => "Activité par mois",
                TimeGranularity.Year  => "Activité par année",
                _ => "Activité"
            };

            ChartsPanel?.UpdateActivitySeries(buckets, _currentGranularity);
        }
        
        // ------------------------------------------------------------
        //  Préservation du scroll
        // ------------------------------------------------------------
        private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is T typed) return typed;
                var result = FindVisualChild<T>(child);
                if (result != null) return result;
            }
            return null;
        }

        private void DataGrid_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (sender is not DataGrid dg) return;

            var sv = FindVisualChild<ScrollViewer>(dg);
            if (sv == null) return;

            bool atTop    = sv.VerticalOffset <= 0;
            bool atBottom = sv.VerticalOffset >= sv.ScrollableHeight;

            if ((e.Delta > 0 && atTop) || (e.Delta < 0 && atBottom))
            {
                e.Handled = true;

                var parent = GetActiveTabScrollViewer();
                if (parent != null)
                {
                    parent.ScrollToVerticalOffset(parent.VerticalOffset - e.Delta);
                }
            }
        }

        private void ScrollParent(int delta)
        {
            var parent = GetActiveTabScrollViewer();
            if (parent != null)
            {
                // delta positif (molette vers le bas) = offset +
                parent.ScrollToVerticalOffset(parent.VerticalOffset + delta);
            }
        }

        private static double GetScrollOffset(DataGrid grid)
        {
            var sv = FindVisualChild<ScrollViewer>(grid);
            return sv?.VerticalOffset ?? 0;
        }

        private void RestoreScrollAsync(DataGrid grid, double offset)
        {
            if (offset <= 0) return;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                var sv = FindVisualChild<ScrollViewer>(grid);
                sv?.ScrollToVerticalOffset(offset);
            }), DispatcherPriority.Loaded);
        }

        private ScrollViewer? GetActiveTabScrollViewer()
        {
            // Onglet Statistiques : 2 sous-onglets, chacun avec son ScrollViewer
            if (StatsSubTabControl != null
                && StatsSubTabControl.IsVisible
                && StatsSubTabControl.SelectedItem is TabItem subTab
                && subTab.Content is ScrollViewer subScroll)
            {
                return subScroll;
            }

            // Autres onglets : Content = ScrollViewer directement
            return MainTabControl.SelectedContent as ScrollViewer;
        }

        private double GetActiveTabScrollOffset()
        {
            return GetActiveTabScrollViewer()?.VerticalOffset ?? 0;
        }

        private void RestoreActiveTabScroll(double offset)
        {
            if (offset <= 0) return;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                GetActiveTabScrollViewer()?.ScrollToVerticalOffset(offset);
            }), DispatcherPriority.Loaded);
        }

        private void StatsScrollViewer_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (sender is ScrollViewer sv)
            {
                sv.ScrollToVerticalOffset(sv.VerticalOffset - e.Delta);
                e.Handled = true;
            }
        }

        // ------------------------------------------------------------
        //  Calcule la hauteur d'un DataGrid selon le nombre de lignes
        // ------------------------------------------------------------
        private static double CalculateDataGridHeight(int rowCount)
        {
            const double headerHeight = 36;       // en-tête + bordure (33 + 3 de sécurité)
            const double rowHeight    = 28;       // hauteur d'une ligne (RowHeight="28")
            const double scrollbarH   = 14;       // scrollbar horizontale (+2 de sécurité)
            const double border       = 2;        // bordures du DataGrid (haut + bas)
            const double margin       = 6;        // marge de sécurité

            int visibleRows;
            if (rowCount <= 0)
                visibleRows = 1;                  // 1 ligne vide minimum
            else
                visibleRows = Math.Min(rowCount, DisplayLimit);

            return headerHeight + (visibleRows * rowHeight) + scrollbarH + border + margin;
        }
                
        private void OpenFileLocation_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn)
                OpenFileLocation(btn.Tag as string);
        }

        private void OpenFileLocation_TextClick(object sender, MouseButtonEventArgs e)
        {
            if (sender is TextBlock tb)
            {
                // Évite que le DataGrid ne consomme le clic pour la sélection de ligne
                e.Handled = true;
                OpenFileLocation(tb.Tag as string);
            }
        }

        private void OpenFileLocation(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return;

            try
            {
                // Cas 1 : le fichier existe → le sélectionner dans l'explorateur
                if (File.Exists(path))
                {
                    Process.Start("explorer.exe", $"/select,\"{path}\"");
                    return;
                }

                // Cas 2 : c'est un dossier → l'ouvrir
                if (Directory.Exists(path))
                {
                    Process.Start("explorer.exe", path);
                    return;
                }

                // Cas 3 : le fichier n'existe plus → ouvrir le dossier parent s'il existe
                string? dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                {
                    Process.Start("explorer.exe", dir);
                    return;
                }

                // Cas 4 : rien n'existe → avertir
                Boite.Show(this, 
                    (LanguageManager.Get("L'emplacement n'existe pas :") ?? "L'emplacement n'existe pas :") + "\n" + path,
                    LanguageManager.Get("Chemin introuvable") ?? "Chemin introuvable",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
            catch (Exception ex)
            {
                Boite.Show(this, 
                    (LanguageManager.Get("Impossible d'ouvrir l'emplacement :") ?? "Impossible d'ouvrir l'emplacement :") + "\n" + ex.Message,
                    LanguageManager.Get("Erreur") ?? "Erreur",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        // ------------------------------------------------------------
        //  M1 : filtres rapides par tableau
        // ------------------------------------------------------------

        /// <summary>
        /// Configure le filtre pour une grille : combo + recherche texte + compteur.
        /// </summary>
        private void SetupFilter<T>(
            DataGrid grid,
            ObservableCollection<T> source,
            Func<T, string> severitySelector,
            Func<T, string> detectorSelector,
            string searchProperties,
            System.Windows.Controls.ComboBox? severityCombo,
            System.Windows.Controls.ComboBox? detectorCombo,
            System.Windows.Controls.TextBox searchBox,
            System.Windows.Controls.TextBlock countLabel)
        {
            var view = CollectionViewSource.GetDefaultView(source);
            if (view == null) return;

            view.Filter = obj =>
            {
                if (obj is not T item) return true;

                // Filtre sévérité
                if (severityCombo != null && severityCombo.SelectedIndex > 0)
                {
                    string selected = (severityCombo.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content?.ToString() ?? "";
                    if (!string.Equals(severitySelector(item), selected, StringComparison.OrdinalIgnoreCase))
                        return false;
                }

                // Filtre détecteur
                if (detectorCombo != null && detectorCombo.SelectedIndex > 0)
                {
                    string selected = detectorCombo.SelectedItem?.ToString() ?? "";
                    if (!string.Equals(detectorSelector(item), selected, StringComparison.OrdinalIgnoreCase))
                        return false;
                }

                // Filtre recherche texte
                if (!string.IsNullOrWhiteSpace(searchBox.Text))
                {
                    string query = searchBox.Text.Trim().ToLowerInvariant();
                    string haystack = searchProperties
                        .Split(';', StringSplitOptions.RemoveEmptyEntries)
                        .Select(prop =>
                        {
                            var pi = typeof(T).GetProperty(prop);
                            return pi?.GetValue(item)?.ToString() ?? "";
                        })
                        .Aggregate((a, b) => a + " " + b)
                        .ToLowerInvariant();

                    if (!haystack.Contains(query))
                        return false;
                }

                return true;
            };

            // Compteur
            void UpdateCount()
            {
                int total = source.Count;
                int visible = 0;
                foreach (var _ in view) visible++;
                countLabel.Text = (total == visible || total == 0)
                    ? ""
                    : $"{visible} / {total}";
            }

            // Recalculer le compteur après chaque refresh
            ((INotifyCollectionChanged)view).CollectionChanged += (_, __) => UpdateCount();
            UpdateCount();
        }

        /// <summary>
        /// Filtre du tableau des IP bloquées : type (IP / processus), sévérité,
        /// origine et recherche texte, combinés.
        ///
        /// La valeur « Scanner » du filtre de sévérité ne compare pas la sévérité
        /// stockée mais le badge affiché : une IP reconnue comme scanner est montrée
        /// ainsi même quand sa sévérité est par exemple Trusted.
        /// </summary>
        private void SetupBlockedFilter()
        {
            var view = CollectionViewSource.GetDefaultView(_blockedIps);
            if (view == null) return;

            view.Filter = obj =>
            {
                if (obj is not BlockedIpRow item) return true;

                // 1. Type
                string type = SelectedTag(cmbBlockedType);
                if (type == "IP" && item.IsProcess) return false;
                if (type == "Processus" && !item.IsProcess) return false;

                // 2. Sévérité (ou badge « Scanner »)
                string severity = SelectedTag(cmbBlockedSeverity);
                if (severity.Length > 0)
                {
                    if (severity == "Scanner")
                    {
                        if (!item.IsKnownScanner) return false;
                    }
                    else if (!string.Equals(item.Severity, severity, StringComparison.OrdinalIgnoreCase))
                    {
                        return false;
                    }
                }

                // 3. Origine
                string origin = SelectedTag(cmbBlockedOrigin);
                if (origin.Length > 0)
                {
                    if (origin == "Aucune")
                    {
                        if (!string.IsNullOrWhiteSpace(item.Origin)
                            && !string.Equals(item.Origin, "Unknown", StringComparison.OrdinalIgnoreCase))
                            return false;
                    }
                    else if (!string.Equals(item.Origin, origin, StringComparison.OrdinalIgnoreCase))
                    {
                        return false;
                    }
                }

                // 4. Recherche texte
                if (!string.IsNullOrWhiteSpace(txtBlockedSearch.Text))
                {
                    string query = txtBlockedSearch.Text.Trim().ToLowerInvariant();
                    string haystack = $"{item.Ip} {item.ProcessPath} {item.Source} {item.Message}"
                        .ToLowerInvariant();
                    if (!haystack.Contains(query)) return false;
                }

                return true;
            };

            // Recalculer le compteur après chaque rafraîchissement
            ((INotifyCollectionChanged)view).CollectionChanged += (_, __) =>
                UpdateFilterCount(BlockedIpsGrid, lblBlockedFilterCount, _blockedIps.Count);

            UpdateFilterCount(BlockedIpsGrid, lblBlockedFilterCount, _blockedIps.Count);
        }

        /// <summary>
        /// Valeur technique de l'élément sélectionné, portée par son Tag. Vide pour
        /// « Tous » / « Toutes », qui n'a pas de Tag. Passer par le Tag évite de
        /// comparer des libellés traduits.
        /// </summary>
        private static string SelectedTag(System.Windows.Controls.ComboBox combo)
        {
            if (combo.SelectedIndex <= 0) return "";
            return (combo.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Tag?.ToString() ?? "";
        }

        // ------------------------------------------------------------
        //  Handlers de changement de filtre
        // ------------------------------------------------------------
        private void ActiveFilter_Changed(object sender, EventArgs e)
        {
            SuspendreAutoRefresh();
            CollectionViewSource.GetDefaultView(_activeIntrusions)?.Refresh();
            UpdateFilterCount(ActiveIntrusionsGrid, lblActiveFilterCount, _activeIntrusions.Count);
        }

        private void PendingFilter_Changed(object sender, EventArgs e)
        {
            SuspendreAutoRefresh();
            CollectionViewSource.GetDefaultView(_pendingProcesses)?.Refresh();
            UpdateFilterCount(PendingProcessesGrid, lblPendingFilterCount, _pendingProcesses.Count);
        }

        private void BlockedFilter_Changed(object sender, EventArgs e)
        {
            SuspendreAutoRefresh();
            CollectionViewSource.GetDefaultView(_blockedIps)?.Refresh();
            UpdateFilterCount(BlockedIpsGrid, lblBlockedFilterCount, _blockedIps.Count);
        }

        private void HistoryFilter_Changed(object sender, EventArgs e)
        {
            SuspendreAutoRefresh();
            CollectionViewSource.GetDefaultView(_alertsHistory)?.Refresh();
            UpdateFilterCount(AlertsHistoryGrid, lblHistoryFilterCount, _alertsHistory.Count);
        }

        private void AuditFilter_Changed(object sender, EventArgs e)
        {
            SuspendreAutoRefresh();
            AppliquerFiltreAudit();
        }

        private void RetriesFilter_Changed(object sender, EventArgs e)
        {
            SuspendreAutoRefresh();
            CollectionViewSource.GetDefaultView(_blockedRetries)?.Refresh();
            UpdateFilterCount(BlockedRetriesGrid, lblRetriesFilterCount, _blockedRetries.Count);
        }

        private static void UpdateFilterCount(DataGrid grid, System.Windows.Controls.TextBlock label, int total)
        {
            if (grid.ItemsSource == null) return;

            int visible = 0;
            foreach (var _ in grid.Items) visible++;

            label.Text = (visible == total || total == 0)
                ? ""
                : $"{visible} / {total}";
        }

        private void AddIgnoredNetwork_Click(object sender, RoutedEventArgs e) => AddPatternToGrid(GridIgnoredNetworks);
        private void AddSafePattern_Click(object sender, RoutedEventArgs e) => AddPatternToGrid(GridSafePatterns);
        private void AddCriticalPattern_Click(object sender, RoutedEventArgs e) => AddPatternToGrid(GridCriticalPatterns);
        private void AddScannerPattern_Click(object sender, RoutedEventArgs e) => AddPatternToGrid(GridScannerPatterns);
        private void AddCrawlerPattern_Click(object sender, RoutedEventArgs e) => AddPatternToGrid(GridCrawlerPatterns);
        private void AddWhitelistPattern_Click(object sender, RoutedEventArgs e) => AddPatternToGrid(GridWhitelistPatterns);

        private void AddPatternToGrid(DataGrid grid)
        {
            // Un ajout de ligne ne leve aucun evenement route : on le signale ici.
            MarquerModifie();

            var list = grid.ItemsSource as List<PatternRow> ?? new List<PatternRow>();
            var newRow = new PatternRow { Value = "" };
            list.Add(newRow);
            grid.ItemsSource = null;
            grid.ItemsSource = list;

            // Scroll vers la nouvelle ligne et active l'édition
            grid.ScrollIntoView(newRow);
            grid.SelectedItem = newRow;
            if (grid.Columns.Count > 0)
            {
                grid.CurrentCell = new DataGridCellInfo(newRow, grid.Columns[0]);
                grid.BeginEdit();
            }
        }

        /// <summary>
        /// Supprime une ligne de la table « Protection des ports » (bouton 🗑).
        /// Le port sera rouvert au prochain « Appliquer ».
        /// </summary>
        private void SupprimerPortGuard_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement fe || fe.DataContext is not PortGuardRow row) return;

            if (GridPortGuard.ItemsSource is ObservableCollection<PortGuardRow> liste)
            {
                MarquerModifie();
                liste.Remove(row);
            }
        }

        /// <summary>
        /// « Appliquer » de la carte Protection des ports : enregistre la table dans
        /// NetMonitor.config, puis fait recharger la config par le service, qui crée
        /// ou retire aussitôt les règles pare-feu (les ports supprimés sont rouverts).
        /// </summary>
        private async void btnApplyPortGuard_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                // Une saisie en cours dans la grille (ligne pas encore validée par Entrée) :
                // on la valide avant de lire, sinon elle serait ignorée.
                GridPortGuard.CommitEdit(DataGridEditingUnit.Cell, true);
                GridPortGuard.CommitEdit(DataGridEditingUnit.Row, true);

                if (!TryLirePortGuard(GridPortGuard, out string valeur, out string erreur))
                {
                    Boite.Show(this, erreur, LanguageManager.Get("NetMonitor") ?? "NetMonitor",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                string configPath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                    "MCEMonitor", "NetMonitor.config");

                Directory.CreateDirectory(Path.GetDirectoryName(configPath)!);

                MergeConfigFile(configPath, new Dictionary<string, string>
                {
                    ["PortGuardRules"] = valeur
                });

                var fi = new FileInfo(configPath);
                _lastConfigWriteTime = fi.LastWriteTime;
                _lastConfigSize      = fi.Length;

                bool reloaded = await NetMonitorIpcClient.ReloadConfigAsync();

                Boite.Show(this,
                    reloaded
                        ? (LanguageManager.Get("Protection des ports appliquée.") ?? "Protection des ports appliquée.")
                        : (LanguageManager.Get("Règles enregistrées, mais le service n'a pas pu être notifié.") ?? "Règles enregistrées, mais le service n'a pas pu être notifié."),
                    LanguageManager.Get("NetMonitor") ?? "NetMonitor", MessageBoxButton.OK,
                    reloaded ? MessageBoxImage.Information : MessageBoxImage.Warning);
            }
            catch (Exception ex)
            {
                Boite.Show(this, (LanguageManager.Get("Erreur :") ?? "Erreur :") + " " + ex.Message);
            }
        }

        /// <summary>
        /// Lit la grille « Protection des ports » et construit la valeur du fichier
        /// (« 3306=hote;8089=hote »). Faux avec un message si une ligne est incomplète
        /// ou si le port n'est pas entre 1 et 65535.
        /// </summary>
        private static bool TryLirePortGuard(DataGrid grid, out string valeur, out string erreur)
        {
            valeur = "";
            erreur = "";

            var morceaux = new List<string>();
            if (grid.ItemsSource is not IEnumerable<PortGuardRow> rows)
                return true;

            foreach (var r in rows)
            {
                string port = (r.PortText ?? "").Trim();
                string hote = (r.Hote ?? "").Trim();

                // Ligne vide (celle proposée par le « + » de la grille) : ignorée.
                if (port.Length == 0 && hote.Length == 0) continue;

                if (!int.TryParse(port, out int p) || p < 1 || p > 65535)
                {
                    erreur = (LanguageManager.Get("Protection des ports : port invalide")
                              ?? "Protection des ports : port invalide") + " : " + port;
                    return false;
                }

                if (hote.Length == 0)
                {
                    erreur = (LanguageManager.Get("Protection des ports : domaine ou IP manquant pour le port")
                              ?? "Protection des ports : domaine ou IP manquant pour le port") + " " + p;
                    return false;
                }

                morceaux.Add(p + "=" + hote);
            }

            valeur = string.Join(";", morceaux);
            return true;
        }

        // ------------------------------------------------------------
        //  Initialisation des filtres au démarrage
        // ------------------------------------------------------------
        private void InitializeAllFilters()
        {
            SetupFilter<GroupedAlertRow>(
                ActiveIntrusionsGrid, _activeIntrusions,
                r => r.Severity, _ => "",
                "RemoteIp;Detectors;Message",
                cmbActiveSeverity, null, txtActiveSearch, lblActiveFilterCount);

            SetupFilter<PendingProcessRow>(
                PendingProcessesGrid, _pendingProcesses,
                r => r.Severity, _ => "",
                "ProcessName;ProcessPath;TrustReason;RemoteIp",
                cmbPendingSeverity, null, txtPendingSearch, lblPendingFilterCount);

            // Le tableau des IP bloquées a son propre filtre : type, sévérité, origine
            // et recherche se combinent. SetupFilter ne convient pas ici, il ne gère
            // que deux sélecteurs et laissait le menu « Type » sans effet.
            SetupBlockedFilter();

            SetupFilter<AlertRow>(
                AlertsHistoryGrid, _alertsHistory,
                r => r.Severity, r => r.Source,
                "RemoteIp;ProcessName;Message;Details;Source",
                cmbHistorySeverity, cmbHistoryDetector, txtHistorySearch, lblHistoryFilterCount);

            SetupFilter<AuditGroupedRow>(
                AuditGrid, _auditGrouped,
                _ => "", r => r.Source,
                "RemoteIp;ProcessName;TrustReason;Details;Source",
                null, cmbAuditDetector, txtAuditSearch, lblAuditFilterCount);

            SetupFilter<BlockedIpRetryRow>(
                BlockedRetriesGrid, _blockedRetries,
                _ => "", _ => "",
                "Ip;OriginalDetector",
                null, null, txtRetriesSearch, lblRetriesFilterCount);
                
            cmbActiveSeverity.SelectedIndex  = 0;
            cmbPendingSeverity.SelectedIndex = 0;
            cmbBlockedType.SelectedIndex     = 0;
            cmbBlockedSeverity.SelectedIndex = 0;
            cmbBlockedOrigin.SelectedIndex   = 0;
            cmbHistorySeverity.SelectedIndex = 0;                
        }
        
        private bool HasActiveSelection()
        {
            return ActiveIntrusionsGrid.SelectedItem != null
                || PendingProcessesGrid.SelectedItem  != null
                || BlockedIpsGrid.SelectedItem        != null;
        }

        // ------------------------------------------------------------
        //  M2 : tri par clic sur les en-têtes (asc → desc → défaut)
        // ------------------------------------------------------------
        private void WireAllGridSorting()
        {
            var grids = new DataGrid[]
            {
                ActiveIntrusionsGrid, PendingProcessesGrid, BlockedIpsGrid,
                AlertsHistoryGrid, AuditGrid, BlockedRetriesGrid,
                ConnectionsGrid, WhitelistGrid
            };

            foreach (var grid in grids)
                grid.Sorting += HandleGridSorting;
        }

        private void HandleGridSorting(object sender, DataGridSortingEventArgs e)
        {
            if (sender is not DataGrid grid) return;

            SuspendreAutoRefresh();
            e.Handled = true;

            var view = CollectionViewSource.GetDefaultView(grid.ItemsSource);
            if (view == null) return;

            var column = e.Column;
            if (string.IsNullOrEmpty(column.SortMemberPath)) return;

            ListSortDirection? currentDir = column.SortDirection;

            // Reset les autres colonnes (un seul tri à la fois)
            foreach (var col in grid.Columns)
            {
                if (col != column) col.SortDirection = null;
            }

            using (view.DeferRefresh())
            {
                view.SortDescriptions.Clear();

                if (currentDir == null)
                {
                    view.SortDescriptions.Add(
                        new SortDescription(column.SortMemberPath, ListSortDirection.Ascending));
                    column.SortDirection = ListSortDirection.Ascending;
                }
                else if (currentDir == ListSortDirection.Ascending)
                {
                    view.SortDescriptions.Add(
                        new SortDescription(column.SortMemberPath, ListSortDirection.Descending));
                    column.SortDirection = ListSortDirection.Descending;
                }
                else
                {
                    column.SortDirection = null;
                    // Aucune SortDescription = retour à l'ordre d'insertion (défaut)
                }
            }

            // L'audit est limité à 12 lignes : le tri doit être réappliqué à la
            // liste complète, sinon il ne bouge que ces 12 lignes.
            if (grid == AuditGrid) AppliquerFiltreAudit();
        }

        // ------------------------------------------------------------
        //  S1 : double-clic contextuel
        // ------------------------------------------------------------
        private void WireAllGridDoubleClick()
        {
            ActiveIntrusionsGrid.MouseDoubleClick += GridDoubleClick;
            PendingProcessesGrid.MouseDoubleClick  += GridDoubleClick;
            BlockedIpsGrid.MouseDoubleClick        += GridDoubleClick;
            AlertsHistoryGrid.MouseDoubleClick     += GridDoubleClick;
            AuditGrid.MouseDoubleClick             += GridDoubleClick;
            BlockedRetriesGrid.MouseDoubleClick    += GridDoubleClick;
            WhitelistGrid.MouseDoubleClick         += GridDoubleClick;
            // ConnectionsGrid : volontairement pas de double-clic
        }

        // ------------------------------------------------------------
        //  Désélection : clic sur zone vide + touche Échap
        // ------------------------------------------------------------
        private void WireAllGridDeselect()
        {
            var grids = new DataGrid[]
            {
                ActiveIntrusionsGrid, PendingProcessesGrid, BlockedIpsGrid,
                AlertsHistoryGrid, AuditGrid, BlockedRetriesGrid,
                ConnectionsGrid, WhitelistGrid
            };

            foreach (var grid in grids)
            {
                grid.PreviewMouseLeftButtonDown += DataGrid_PreviewMouseLeftButtonDown;
                grid.PreviewKeyDown             += DataGrid_PreviewKeyDown;
            }
        }

        // Clic sur le fond de l'onglet Interceptions (titre, libelle, zone vide) :
        // le focus clavier ne bouge pas, donc la teinte de selection resterait affichee.
        // On ne deselectionne que si le clic ne vise ni une ligne de tableau, ni un
        // bouton, une liste ou un champ (sinon les boutons d'action perdraient la ligne).
        private void InterceptionsRoot_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            var hit = e.OriginalSource as DependencyObject;
            while (hit != null)
            {
                if (hit is DataGrid or DataGridRow or ButtonBase or ComboBox or TextBoxBase or ScrollBar)
                    return;

                hit = hit is Visual or Visual3D
                    ? VisualTreeHelper.GetParent(hit)
                    : LogicalTreeHelper.GetParent(hit);
            }

            if (BlockedRetriesGrid.SelectedItem != null)
            {
                BlockedRetriesGrid.SelectedItem = null;
                BlockedRetriesGrid.CurrentCell  = default;
            }
        }

        private void DataGrid_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is not DataGrid grid) return;

            // Remonte la chaîne visuelle pour voir si on est sur une DataGridRow
            var hit = e.OriginalSource as DependencyObject;
            while (hit != null && hit is not DataGridRow)
            {
                hit = VisualTreeHelper.GetParent(hit);
            }

            // Si pas de DataGridRow dans la chaîne → clic sur zone vide
            // (en-tête, fond du DataGrid, ScrollViewer vide…)
            if (hit == null)
            {
                grid.SelectedItem = null;
                grid.CurrentCell  = default;   // évite un focus fantôme sur la dernière cellule
            }
        }

        private void DataGrid_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape && sender is DataGrid grid)
            {
                if (grid.SelectedItem != null)
                {
                    grid.SelectedItem = null;
                    grid.CurrentCell  = default;
                    e.Handled = true;
                }
            }
        }

        private void GridDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (sender is not DataGrid grid) return;

            // IP lookup
            if (grid == ActiveIntrusionsGrid && grid.SelectedItem is GroupedAlertRow activeRow)
            {
                OpenIpLookup(activeRow.RemoteIp);
                return;
            }

            if (grid == AlertsHistoryGrid && grid.SelectedItem is AlertRow histRow)
            {
                OpenIpLookup(histRow.RemoteIp);
                return;
            }

            if (grid == AuditGrid && grid.SelectedItem is AuditGroupedRow auditRow)
            {
                OpenIpLookup(auditRow.RemoteIp);
                return;
            }

            if (grid == BlockedIpsGrid && grid.SelectedItem is BlockedIpRow blockedRow)
            {
                if (blockedRow.IsProcess)
                    OpenFileLocation(blockedRow.ProcessPath);
                else
                    OpenIpLookup(blockedRow.Ip);
                return;
            }

            // Ouvrir l'emplacement du fichier
            if (grid == PendingProcessesGrid && grid.SelectedItem is PendingProcessRow pendingRow)
            {
                OpenFileLocation(pendingRow.ProcessPath);
                return;
            }

            if (grid == WhitelistGrid && grid.SelectedItem is WhitelistEntryRow wlRow)
            {
                OpenFileLocation(wlRow.Path);
                return;
            }

            // Copier l'IP
            if (grid == BlockedRetriesGrid && grid.SelectedItem is BlockedIpRetryRow retryRow)
            {
                if (!string.IsNullOrWhiteSpace(retryRow.Ip))
                {
                    try { Clipboard.SetText(retryRow.Ip); } catch { }
                    StatusText.Text = $"IP {retryRow.Ip} copiée dans le presse-papier";
                }
                return;
            }
        }

        private void OpenIpLookup(string? ip)
        {
            if (string.IsNullOrWhiteSpace(ip)) return;

            try
            {
                string template = LoadIpLookupUrl();
                string url = template.Replace("{ip}", Uri.EscapeDataString(ip));

                Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
            }
            catch (Exception ex)
            {
                Boite.Show(this, (LanguageManager.Get("Impossible d'ouvrir le navigateur :") ?? "Impossible d'ouvrir le navigateur :") + " " + ex.Message,
                    LanguageManager.Get("Erreur") ?? "Erreur", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        // ------------------------------------------------------------
        //  S2 : indicateur d'action en cours
        // ------------------------------------------------------------
        private void SetBusy(string message)
        {
            StatusText.Text = message;
            StatusDot.Fill = new SolidColorBrush(Color.FromRgb(0xFF, 0xB9, 0x00)); // orange
        }

        private void ClearBusy()
        {
            StatusDot.Fill = VertStatut; // vert
            // Le prochain RefreshSafe réécrira StatusText de toute façon
        }

        /// <summary>
        /// Exécute une action de refresh en préservant la ligne sélectionnée,
        /// identifiée par une clé métier (ex. IP, chemin de fichier…).
        /// </summary>
        private static void RefreshPreservingSelection<T>(
            DataGrid grid,
            Func<T, string?> keySelector,
            Action refreshAction)
        {
            // 1. Mémoriser la clé de la ligne sélectionnée
            string? savedKey = null;
            if (grid.SelectedItem is T selected)
                savedKey = keySelector(selected);

            // 2. Rafraîchir
            refreshAction();

            // 3. Restaurer si possible
            if (string.IsNullOrEmpty(savedKey))
                return;

            if (grid.ItemsSource is null)
                return;

            foreach (var item in grid.Items)
            {
                if (item is T candidate && keySelector(candidate) == savedKey)
                {
                    grid.SelectedItem = candidate;
                    grid.ScrollIntoView(candidate);
                    break;
                }
            }
        }
        
        private async Task CheckPersistentProblemsAsync()
        {
            try
            {
                var problems = await NetMonitorIpcClient.GetPersistentProblemsAsync();
                if (problems == null || problems.Count == 0) return;

                var now = DateTime.UtcNow;

                // ────────────────────────────────────────────────────────
                //  Purge des entrées expirées (TTL 24h)
                // ────────────────────────────────────────────────────────
                if (_notifiedProblems.Count > 0)
                {
                    var staleKeys = _notifiedProblems
                        .Where(kv => (now - kv.Value) > ProblemNotificationTtl)
                        .Select(kv => kv.Key)
                        .ToList();

                    foreach (var key in staleKeys)
                        _notifiedProblems.TryRemove(key, out _);
                }

                // Ceinture + bretelles : si malgré la TTL on dépasse la limite,
                // on purge les plus anciennes (protection contre les cas pathologiques)
                if (_notifiedProblems.Count > MaxNotifiedProblems)
                {
                    var oldest = _notifiedProblems
                        .OrderBy(kv => kv.Value)
                        .Take(_notifiedProblems.Count - MaxNotifiedProblems + 50)
                        .Select(kv => kv.Key)
                        .ToList();

                    foreach (var key in oldest)
                        _notifiedProblems.TryRemove(key, out _);
                }

                // ────────────────────────────────────────────────────────
                //  Notification des nouveaux problèmes
                // ────────────────────────────────────────────────────────
                foreach (var p in problems)
                {
                    string key = $"{p.Category}:{p.Message}";

                    // Déjà notifié récemment ? skip
                    if (_notifiedProblems.TryGetValue(key, out var lastNotified)
                        && (now - lastNotified) < ProblemNotificationTtl)
                        continue;

                    _notifiedProblems[key] = now;

                    // On passe sur le thread UI pour afficher la popup
                    _ = Dispatcher.BeginInvoke(new Action(() =>
                    {
                        // ... popup inchangée ...
                    }));
                }
            }
            catch
            {
                // Silencieux : ne pas polluer la boucle de refresh
            }
        }
        
        private async void ChangeSeverity_Click(object sender, RoutedEventArgs e)
        {
            if (BlockedIpsGrid.SelectedItem is not BlockedIpRow row)
            {
                Boite.Show(this, 
                    LanguageManager.Get("Sélectionnez d'abord une IP bloquée dans le tableau.") ?? "Sélectionnez d'abord une IP bloquée dans le tableau.",
                    LanguageManager.Get("NetMonitor") ?? "NetMonitor", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (row.IsProcess)
            {
                Boite.Show(this, 
                    (LanguageManager.Get("La sévérité des processus n'est pas modifiable manuellement.\n") ?? "La sévérité des processus n'est pas modifiable manuellement.\n") +
                    LanguageManager.Get("Elle dépend du détecteur qui a signalé le processus.") ?? "Elle dépend du détecteur qui a signalé le processus.",
                    LanguageManager.Get("NetMonitor") ?? "NetMonitor", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var picker = new SeverityPickerWindow(
                row.Ip,
                row.Severity,
                row.HasManualSeverity)
            {
                Owner = this
            };

            if (picker.ShowDialog() != true) return;

            string selected = picker.SelectedSeverity;

            SetBusy($"Changement de sévérité de {row.Ip}…");

            bool ok = await NetMonitorIpcClient.SetManualSeverityAsync(row.Ip, selected);

            ClearBusy();

            if (!ok)
            {
                Boite.Show(this, 
                    (LanguageManager.Get("Échec du changement de sévérité.\n") ?? "Échec du changement de sévérité.\n") +
                    LanguageManager.Get("L'IP a peut-être été débloquée entre-temps.") ?? "L'IP a peut-être été débloquée entre-temps.",
                    LanguageManager.Get("NetMonitor") ?? "NetMonitor", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            await RefreshSafe();
        }

        private async void ChangeOrigin_Click(object sender, RoutedEventArgs e)
        {
            if (BlockedIpsGrid.SelectedItem is not BlockedIpRow row)
            {
                Boite.Show(this, 
                    LanguageManager.Get("Sélectionnez d'abord une IP bloquée dans le tableau.") ?? "Sélectionnez d'abord une IP bloquée dans le tableau.",
                    LanguageManager.Get("NetMonitor") ?? "NetMonitor", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (row.IsProcess)
            {
                Boite.Show(this, 
                    (LanguageManager.Get("L'origine des processus n'est pas modifiable manuellement.\n") ?? "L'origine des processus n'est pas modifiable manuellement.\n") +
                    LanguageManager.Get("Elle dépend du détecteur qui a signalé le processus.") ?? "Elle dépend du détecteur qui a signalé le processus.",
                    LanguageManager.Get("NetMonitor") ?? "NetMonitor", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var picker = new OriginPickerWindow(row.Ip, row.Origin, false)
            {
                Owner = this
            };

            if (picker.ShowDialog() != true) return;

            string selected = picker.SelectedOrigin;

            SetBusy($"Changement d'origine de {row.Ip}…");

            bool ok = await NetMonitorIpcClient.SetBlockedIpOriginAsync(row.Ip, selected);

            ClearBusy();

            if (!ok)
            {
                Boite.Show(this, 
                    (LanguageManager.Get("Échec du changement d'origine.\n") ?? "Échec du changement d'origine.\n") +
                    LanguageManager.Get("L'IP a peut-être été débloquée entre-temps.") ?? "L'IP a peut-être été débloquée entre-temps.",
                    LanguageManager.Get("NetMonitor") ?? "NetMonitor", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            await RefreshSafe();
        }

        private async void ChangeRetryOrigin_Click(object sender, RoutedEventArgs e)
        {
            if (BlockedRetriesGrid.SelectedItem is not BlockedIpRetryRow row)
            {
                Boite.Show(this, 
                    LanguageManager.Get("Sélectionnez d'abord une IP dans le tableau des interceptions.") ?? "Sélectionnez d'abord une IP dans le tableau des interceptions.",
                    LanguageManager.Get("NetMonitor") ?? "NetMonitor", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var picker = new OriginPickerWindow(row.Ip, row.Origin, false)
            {
                Owner = this
            };

            if (picker.ShowDialog() != true) return;

            string selected = picker.SelectedOrigin;

            SetBusy($"Changement d'origine de {row.Ip}…");

            bool ok = await NetMonitorIpcClient.SetBlockedIpOriginAsync(row.Ip, selected);

            ClearBusy();

            if (!ok)
            {
                Boite.Show(this, 
                    LanguageManager.Get("Échec du changement d'origine.") ?? "Échec du changement d'origine.",
                    LanguageManager.Get("NetMonitor") ?? "NetMonitor", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            await RefreshSafe();
        }

        // ============================================================
        //  Handlers pour les boutons de l'onglet "Historique"
        //  (acceptent AlertRow ET AuditGroupedRow)
        // ============================================================
        private async void HistoryChangeSeverity_Click(object sender, RoutedEventArgs e)
        {
            var (ip, severity, _, _, _, _) = GetSelectedHistoryInfo();
            if (string.IsNullOrWhiteSpace(ip)) { /* message */ return; }

            var picker = new SeverityPickerWindow(ip, severity ?? "Info", false) { Owner = this };
            if (picker.ShowDialog() != true) return;

            SetBusy($"Changement de sévérité de {ip}…");
            bool ok = await NetMonitorIpcClient.SetManualSeverityAsync(ip, picker.SelectedSeverity);
            ClearBusy();

            if (!ok) { /* message d'erreur */ return; }
            await RefreshSafe();
        }

        private async void HistoryAddPattern_Click(object sender, RoutedEventArgs e)
        {
            var (ip, _, isp, org, reverseDns, _) = GetSelectedHistoryInfo();
            if (string.IsNullOrWhiteSpace(ip)) { /* message */ return; }

            var tempRow = new BlockedIpRow { Ip = ip, Isp = isp, Org = org, ReverseDns = reverseDns };
            var picker = new PatternPickerWindow(tempRow) { Owner = this };
            if (picker.ShowDialog() != true) return;

            SetBusy($"Ajout du pattern '{picker.SelectedValue}' à la liste '{picker.SelectedList}'…");
            bool ok = await NetMonitorIpcClient.AddPatternAsync(picker.SelectedList, picker.SelectedValue);
            ClearBusy();

            if (!ok) { /* message */ return; }
            await RefreshSafe();
        }

        private async void HistoryChangeOrigin_Click(object sender, RoutedEventArgs e)
        {
            var (ip, _, _, _, _, origin) = GetSelectedHistoryInfo();
            if (string.IsNullOrWhiteSpace(ip)) { /* message */ return; }

            var picker = new OriginPickerWindow(ip, origin, false) { Owner = this };
            if (picker.ShowDialog() != true) return;

            SetBusy($"Changement d'origine de {ip}…");

            // Une IP peut n'exister que dans l'historique ou l'audit, sans être bloquée :
            // c'est le cas courant des IP Google, jamais bloquées. La commande « bloquée »
            // ne les connaît pas et échouait silencieusement.
            bool estBloquee = _blockedIps.Any(b =>
                string.Equals(b.Ip, ip, StringComparison.OrdinalIgnoreCase));

            bool ok = estBloquee
                ? await NetMonitorIpcClient.SetBlockedIpOriginAsync(ip, picker.SelectedOrigin)
                : await NetMonitorIpcClient.SetHistoryOriginAsync(ip, picker.SelectedOrigin);

            ClearBusy();

            if (!ok) { /* message d'erreur */ return; }
            await RefreshSafe();
        }

        /// <summary>
        /// Extrait (ip, severity, isp, org, reverseDns, origin) de la ligne sélectionnée
        /// dans l'onglet Historique (fonctionne pour AlertRow ET AuditGroupedRow).
        /// Retourne (null, null, null, null, null, "Unknown") si rien n'est sélectionné.
        /// </summary>
        private (string? Ip, string? Severity, string? Isp, string? Org, string? ReverseDns, string Origin) GetSelectedHistoryInfo()
        {
            // Priorité à la grille qui a le focus clavier
            object? selected = null;

            if (AuditGrid.IsKeyboardFocusWithin && AuditGrid.SelectedItem != null)
                selected = AuditGrid.SelectedItem;
            else if (AlertsHistoryGrid.IsKeyboardFocusWithin && AlertsHistoryGrid.SelectedItem != null)
                selected = AlertsHistoryGrid.SelectedItem;
            else
                selected = AuditGrid.SelectedItem ?? AlertsHistoryGrid.SelectedItem;

            return selected switch
            {
                AlertRow a        => (a.RemoteIp, a.Severity, a.Isp, a.Org, a.ReverseDns, a.Origin ?? "Unknown"),
                AuditGroupedRow a => (a.RemoteIp, a.Severity, a.Isp, a.Org, a.ReverseDns, a.Origin ?? "Unknown"),
                _                 => (null, null, null, null, null, "Unknown")
            };
        }

        private async void MarkSafe_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button btn || btn.Tag is not string ip) return;
            if (string.IsNullOrWhiteSpace(ip)) return;

            var confirm = Boite.Show(this, 
                string.Format(LanguageManager.Get("Marquer {0} comme Safe (liste Microsoft vérifiée) ?") ?? "Marquer {0} comme Safe (liste Microsoft vérifiée) ?", ip) + "\n\n" +
                (LanguageManager.Get("Cette alerte sera déplacée dans le tableau vert « Alertes ignorées ». ") ?? "Cette alerte sera déplacée dans le tableau vert « Alertes ignorées ». ") +
                LanguageManager.Get("Les futures alertes sur cette IP seront aussi automatiquement classées Safe.") ?? "Les futures alertes sur cette IP seront aussi automatiquement classées Safe.",
                LanguageManager.Get("Confirmation") ?? "Confirmation",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (confirm != MessageBoxResult.Yes) return;

            SetBusy($"Marquage Safe de {ip}…");
            bool ok = await NetMonitorIpcClient.MarkSafeAsync(ip);
            ClearBusy();

            if (!ok)
            {
                Boite.Show(this, 
                    (LanguageManager.Get("Échec du marquage Safe.\n") ?? "Échec du marquage Safe.\n") +
                    LanguageManager.Get("L'IP a peut-être déjà été traitée entre-temps.") ?? "L'IP a peut-être déjà été traitée entre-temps.",
                    LanguageManager.Get("NetMonitor") ?? "NetMonitor", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            await RefreshSafe();
        }

        private async void AddPatternFromBlockedIp_Click(object sender, RoutedEventArgs e)
        {
            if (BlockedIpsGrid.SelectedItem is not BlockedIpRow row)
            {
                Boite.Show(this, 
                    LanguageManager.Get("Sélectionnez d'abord une IP bloquée dans le tableau.") ?? "Sélectionnez d'abord une IP bloquée dans le tableau.",
                    LanguageManager.Get("NetMonitor") ?? "NetMonitor", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var picker = new PatternPickerWindow(row) { Owner = this };
            if (picker.ShowDialog() != true) return;

            SetBusy($"Ajout du pattern '{picker.SelectedValue}' à la liste '{picker.SelectedList}'…");

            bool ok = await NetMonitorIpcClient.AddPatternAsync(picker.SelectedList, picker.SelectedValue);
            ClearBusy();

            if (!ok)
            {
                Boite.Show(this, 
                    LanguageManager.Get("Échec de l'ajout du pattern.\nLe service n'a peut-être pas pu être notifié.") ?? "Échec de l'ajout du pattern.\nLe service n'a peut-être pas pu être notifié.",
                    LanguageManager.Get("NetMonitor") ?? "NetMonitor", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            await RefreshSafe();
        }

        private async Task InitializeAsync()
        {
            // Attend que le service soit joignable (max 15s)
            for (int i = 0; i < 30; i++)
            {
                var status = await NetMonitorIpcClient.GetStatus();
                if (status != null) break;
                await Task.Delay(500);
            }

            // Charge les réglages et la config Web (le service est prêt)
            LoadSettings();
            await LoadWebConfig();
            await RefreshStatsAsync();
            await RefreshSafe();
            await RefreshTrustedDevicesAsync();            
        }
        
        // ============================================================
        //  OTP par email
        // ============================================================
        private async void ToggleOtp_Checked(object sender, RoutedEventArgs e)
        {
            if (_loadingOtpConfig) return;
            await ApplyOtpConfig(true);
        }

        private async void ToggleOtp_Unchecked(object sender, RoutedEventArgs e)
        {
            if (_loadingOtpConfig) return;
            await ApplyOtpConfig(false);
        }

        private async Task ApplyOtpConfig(bool enabled)
        {
            try
            {
                string configPath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                    "MCEMonitor", "NetMonitor.web.config");

                if (!File.Exists(configPath))
                {
                    Boite.Show(this, LanguageManager.Get("NetMonitor.web.config introuvable.") ?? "NetMonitor.web.config introuvable.",
                        LanguageManager.Get("Erreur") ?? "Erreur", MessageBoxButton.OK, MessageBoxImage.Error);
                    return;
                }

                // Déprotège temporairement (le fichier est en lecture seule pour Users)
                try
                {
                    var psi = new System.Diagnostics.ProcessStartInfo("icacls",
                        $"\"{configPath}\" /grant \"*S-1-5-32-544:(F)\"")
                    {
                        CreateNoWindow = true,
                        UseShellExecute = false
                    };
                    using var p = System.Diagnostics.Process.Start(psi);
                    p?.WaitForExit(3000);
                }
                catch { }

                var lines = new List<string>(File.ReadAllLines(configPath));

                bool found = false;
                for (int i = 0; i < lines.Count; i++)
                {
                    if (lines[i].TrimStart().StartsWith("OtpEnabled=", StringComparison.OrdinalIgnoreCase))
                    {
                        lines[i] = $"OtpEnabled={(enabled ? "true" : "false")}";
                        found = true;
                        break;
                    }
                }
                if (!found)
                    lines.Add($"OtpEnabled={(enabled ? "true" : "false")}");

                File.WriteAllLines(configPath, lines);

                // Restaure la protection
                try
                {
                    var psi = new System.Diagnostics.ProcessStartInfo("icacls",
                        $"\"{configPath}\" /inheritance:r " +
                        $"/grant \"*S-1-5-18:(F)\" " +
                        $"/grant \"*S-1-5-32-544:(F)\" " +
                        $"/grant \"*S-1-5-32-545:(R)\"")
                    {
                        CreateNoWindow = true,
                        UseShellExecute = false
                    };
                    using var p = System.Diagnostics.Process.Start(psi);
                    p?.WaitForExit(3000);
                }
                catch { }

                Boite.Show(this, 
                    enabled
                        ? "OTP activé. Un code sera demandé avant chaque action critique (bloquer, débloquer, marquer safe…).\n\n" +
                          LanguageManager.Get("Les pages en lecture seule (/stats, /api/*) restent accessibles sans OTP.") ?? "Les pages en lecture seule (/stats, /api/*) restent accessibles sans OTP."
                        : "OTP désactivé. Les actions critiques ne demanderont plus de code.",
                    LanguageManager.Get("NetMonitor") ?? "NetMonitor", MessageBoxButton.OK, MessageBoxImage.Information);

                // Recharge la config du service pour prise en compte immédiate
                await NetMonitorIpcClient.ReloadConfigAsync();
            }
            catch (Exception ex)
            {
                Boite.Show(this, (LanguageManager.Get("Erreur :") ?? "Erreur :") + " " + ex.Message,
                    LanguageManager.Get("NetMonitor") ?? "NetMonitor", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        
        /// <summary>
        /// Récupère la liste des valeurs non vides d'un DataGrid de patterns.
        /// </summary>
        private static List<string> GetPatternsFromGrid(DataGrid grid)
        {
            if (grid.ItemsSource is not IEnumerable<PatternRow> rows)
                return new List<string>();

            return rows
                .Select(r => r.Value?.Trim())
                .Where(v => !string.IsNullOrWhiteSpace(v))
                .ToList()!;
        }                        
    
        // ============================================================
        //  Adresses des listes officielles
        // ============================================================
        private void SurEditerUrlMicrosoft(object sender, RoutedEventArgs e)
        {
            var champs = new List<(string, string)>
            {
                ("Microsoft", _urlMicrosoft)
            };

            var fenetre = new FenetreUrlListe(
                LanguageManager.Get("Liste officielle Microsoft") ?? "Liste officielle Microsoft", champs)
            { Owner = this };

            if (fenetre.ShowDialog() != true) return;

            _urlMicrosoft = fenetre.Valeurs[0];
        }

        private void SurEditerUrlGoogle(object sender, RoutedEventArgs e)
        {
            var champs = new List<(string, string)>
            {
                (LanguageManager.Get("Robots communs") ?? "Robots communs", _urlGoogleCommon),
                (LanguageManager.Get("Robots spéciaux") ?? "Robots spéciaux", _urlGoogleSpecial),
                (LanguageManager.Get("Robots déclenchés par l’utilisateur") ?? "Robots déclenchés par l'utilisateur", _urlGoogleUser)
            };

            var fenetre = new FenetreUrlListe(
                LanguageManager.Get("Liste officielle Google") ?? "Liste officielle Google", champs)
            { Owner = this };

            if (fenetre.ShowDialog() != true) return;

            _urlGoogleCommon  = fenetre.Valeurs[0];
            _urlGoogleSpecial = fenetre.Valeurs[1];
            _urlGoogleUser    = fenetre.Valeurs[2];
        }

        private void SurEditerUrlAws(object sender, RoutedEventArgs e)
        {
            var champs = new List<(string, string)>
            {
                ("Amazon Web Services", _urlAws)
            };

            var fenetre = new FenetreUrlListe(
                LanguageManager.Get("Liste officielle Amazon") ?? "Liste officielle Amazon", champs)
            { Owner = this };

            if (fenetre.ShowDialog() != true) return;

            _urlAws = fenetre.Valeurs[0];
        }
    
        /// <summary>
        /// Retire l'intrusion sélectionnée du tableau, sans blocage ni whitelist.
        /// Un simple effacement : si la même adresse revient, elle réapparaîtra.
        /// </summary>
        private async void IgnoreSelected_Click(object sender, RoutedEventArgs e)
        {
            if (ActiveIntrusionsGrid.SelectedItem is not GroupedAlertRow row)
            {
                Boite.Show(this,
                    LanguageManager.Get("Sélectionnez d'abord une intrusion dans le tableau du haut.") ?? "Sélectionnez d'abord une intrusion dans le tableau du haut.",
                    LanguageManager.Get("NetMonitor") ?? "NetMonitor", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            string? ip = row.RemoteIp ?? ExtractIpFromMessage(row.Message);

            if (string.IsNullOrWhiteSpace(ip))
            {
                Boite.Show(this,
                    LanguageManager.Get("Impossible d'extraire une adresse IP depuis cette ligne.") ?? "Impossible d'extraire une adresse IP depuis cette ligne.",
                    LanguageManager.Get("NetMonitor") ?? "NetMonitor", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            SetBusy($"Effacement de {ip}…");

            bool ok = await NetMonitorIpcClient.IgnoreIpAsync(ip);

            ClearBusy();

            if (!ok)
            {
                Boite.Show(this,
                    string.Format(LanguageManager.Get("Échec de l'effacement de {0}.") ?? "Échec de l'effacement de {0}.", ip),
                    LanguageManager.Get("NetMonitor") ?? "NetMonitor", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            await RefreshSafe();
        }

    }

    // ============================================================
    //  ViewModels
    // ============================================================


    /// <summary>
    /// Pastilles de couleur des tableaux (IPsum, WinDivert, ETW) : mêmes tons que
    /// les logos de la fiche d'IP — vert / orange / rouge.
    /// </summary>
    public static class Pastilles
    {
        public static readonly Brush Vert   = Figee(0x6C, 0xCB, 0x5F);
        public static readonly Brush Orange = Figee(0xFF, 0xB9, 0x00);
        public static readonly Brush Rouge  = Figee(0xD3, 0x2F, 0x2F);

        private static Brush Figee(byte r, byte g, byte b)
        {
            var br = new SolidColorBrush(Color.FromRgb(r, g, b));
            br.Freeze();
            return br;
        }

        /// <summary>IPsum : niveau 7+ rouge, 5-6 orange, sinon vert.</summary>
        public static Brush Ipsum(int niveau)
            => niveau >= 7 ? Rouge : niveau >= 5 ? Orange : Vert;

        /// <summary>Voie : Critical/High rouge, Warning/Info/ToCheck orange, sinon vert.</summary>
        public static Brush TonVoie(string? severite)
            => severite == "Critical" || severite == "High" ? Rouge
             : severite == "Warning" || severite == "Info" || severite == "ToCheck" ? Orange
             : Vert;

        public static readonly Brush Contour = Figee(0x5A, 0x6B, 0x7C);

        /// <summary>Remplissage d'une pastille de voie : la couleur de sévérité si la
        /// voie a vu l'IP, sinon transparent (le contour du thème dessine le rond vide).</summary>
        public static Brush Remplissage(IEnumerable<string>? voies, string attendue, string? severite)
            => voies != null && voies.Any(v => string.Equals(v, attendue, StringComparison.OrdinalIgnoreCase))
                   ? TonVoie(severite) : Brushes.Transparent;

        public static Visibility VisVoie(IEnumerable<string>? voies, string attendue)
            => voies != null && voies.Any(v => string.Equals(v, attendue, StringComparison.OrdinalIgnoreCase))
                   ? Visibility.Visible : Visibility.Hidden;

        public static string TooltipIpsum(int niveau)
            => niveau > 0 ? $"IPsum : niveau {niveau} / 10" : "IPsum : absente des listes";
    }


    public class AlertRow
    {
        public DateTime Timestamp   { get; set; }
        public string TimestampText => Timestamp.ToString("dd/MM HH:mm:ss");
        public string Severity      { get; set; } = "";
        public string Source        { get; set; } = "";
        public string Message       { get; set; } = "";
        public string? Details      { get; set; }
        public string? RemoteIp     { get; set; }
        public int RemotePort       { get; set; }
        public int LocalPort        { get; set; }
        public int Pid              { get; set; }
        public string? ProcessName  { get; set; }
        public string? ProcessPath  { get; set; }
        public string? TrustReason  { get; set; }
        public bool IsKnownScanner  { get; set; }
        public string? Country      { get; set; }
        public string? CountryCode  { get; set; }
        public string? Isp          { get; set; }
        public string? Org          { get; set; }       
        public string? ReverseDns   { get; set; }            
        public bool IsOutbound      { get; set; }
        public string Origin        { get; set; } = "Unknown";
        public string Voie { get; set; } = "";
        public List<string> Voies { get; set; } = new();
        public int IpsumNiveau { get; set; }

        // Pastilles des tableaux (mêmes tons que les logos de la fiche).
        public Brush CouleurIpsum      => Pastilles.Ipsum(IpsumNiveau);
        public Brush CouleurVoie       => Pastilles.TonVoie(Severity);
        public Visibility VisWinDivert => Pastilles.VisVoie(Voies, "WinDivert");
        public Visibility VisEtw       => Pastilles.VisVoie(Voies, "ETW");
        public Brush RemplissageWinDivert => Pastilles.Remplissage(Voies, "WinDivert", Severity);
        public Brush RemplissageEtw       => Pastilles.Remplissage(Voies, "ETW", Severity);
        public Brush ContourPastille      => Pastilles.Contour;
        public string TooltipIpsum     => Pastilles.TooltipIpsum(IpsumNiveau);
        public string TooltipVoie      => Voies.Count > 0 ? "Voie : " + string.Join(", ", Voies) : "";
                
        public string TrafficDirectionIcon      => IsOutbound ? "→" : "←";
        public string TrafficDirectionTooltip   => IsOutbound ? "Trafic sortant" : "Trafic entrant";

        public string CountryDisplay            => string.IsNullOrWhiteSpace(Country)     ? "-" :
            string.IsNullOrWhiteSpace(CountryCode) ? Country :
            $"{Country} ({CountryCode})";

        public string IspDisplay                => string.IsNullOrWhiteSpace(Isp) ? "-" : Isp;
        public string OrgDisplay                => string.IsNullOrWhiteSpace(Org)        ? "-" : Org;
        public string ReverseDnsDisplay         => string.IsNullOrWhiteSpace(ReverseDns) ? "-" : ReverseDns;
        public string BadgeText                 => IsKnownScanner ? "Scanner" : Severity;

        public string ProcessDisplay
        {
            get
            {
                if (string.IsNullOrWhiteSpace(ProcessName)) return "-";
                if (Pid > 0) return $"{ProcessName} ({Pid})";
                return ProcessName;
            }
        }

        public string PidDisplay            => Pid > 0 ? Pid.ToString() : "-";

        public string ProcessNameDisplay    => string.IsNullOrWhiteSpace(ProcessName) ? "-" : ProcessName;

        public string ProcessPathDisplay    => string.IsNullOrWhiteSpace(ProcessPath) ? "-" :
            ProcessPath.Length             <= 60 ? ProcessPath : "…" + ProcessPath.Substring(ProcessPath.Length - 57);

        public string TrustReasonDisplay    => string.IsNullOrWhiteSpace(TrustReason) ? "-" : TrustReason;

        public string DetailsDisplay
        {
            get
            {
                if (string.IsNullOrWhiteSpace(Details)) return "-";
                return Details.Length <= 120
                    ? Details
                    : Details.Substring(0, 117) + "…";
            }
        }
        
        // Stub pour le SeverityBadgeTemplate (ne s'applique qu'aux IP bloquées)
        public bool HasManualSeverity => false;

        public string ManualSeverityTooltip =>
            IsKnownScanner
                ? "Scanner de recherche légitime"
                : $"Sévérité : {Severity}";
    }

    public class BlockedIpRow
    {
        public string Ip                        { get; set; } = "";
        public DateTime BlockedAt               { get; set; }
        public string BlockedAtText             => BlockedAt.ToString("dd/MM/yyyy HH:mm:ss");        
        public string Source                    { get; set; } = "";
        public string Message                   { get; set; } = "";
        public string? Details                  { get; set; }
        public string Severity                  { get; set; } = "-";
        public bool IsProcess                   { get; set; }
        public string? ProcessPath              { get; set; }
        public string TypeDisplay               => IsProcess ? "Processus" : "IP";
        public string IpDisplay                 => IsProcess ? (ProcessPath ?? Ip) : Ip;
        public string? ManualSeverity           { get; set; }
        public DateTime? ManualSeveritySetAt    { get; set; }
        public bool HasManualSeverity           => !string.IsNullOrEmpty(ManualSeverity);
        public bool IsKnownScanner              { get; set; }
        public string BadgeText                 => IsKnownScanner ? "Scanner" : Severity;
        public string? Country                  { get; set; }
        public string? CountryCode              { get; set; }
        public string? Isp                      { get; set; }
        public bool IsOutbound                  { get; set; }
        public string TrafficDirectionIcon      => IsOutbound ? "→" : "←";
        public string TrafficDirectionTooltip   => IsOutbound ? "Trafic sortant" : "Trafic entrant";
        public string? Org                      { get; set; }
        public string? ReverseDns               { get; set; }
        public string Origin                    { get; set; } = "Unknown";                
        public string Voie { get; set; } = "";
        public List<string> Voies { get; set; } = new();
        public int IpsumNiveau { get; set; }

        // Pastilles des tableaux (mêmes tons que les logos de la fiche).
        public Brush CouleurIpsum      => Pastilles.Ipsum(IpsumNiveau);
        public Brush CouleurVoie       => Pastilles.TonVoie(Severity);
        public Visibility VisWinDivert => Pastilles.VisVoie(Voies, "WinDivert");
        public Visibility VisEtw       => Pastilles.VisVoie(Voies, "ETW");
        public Brush RemplissageWinDivert => Pastilles.Remplissage(Voies, "WinDivert", Severity);
        public Brush RemplissageEtw       => Pastilles.Remplissage(Voies, "ETW", Severity);
        public Brush ContourPastille      => Pastilles.Contour;
        public string TooltipIpsum     => Pastilles.TooltipIpsum(IpsumNiveau);
        public string TooltipVoie      => Voies.Count > 0 ? "Voie : " + string.Join(", ", Voies) : "";

        public string CountryDisplay
        {
            get
            {
                if (string.IsNullOrWhiteSpace(Country)) return "-";
                if (string.IsNullOrWhiteSpace(CountryCode)) return Country;
                return $"{Country} ({CountryCode})";
            }
        }

        public string IspDisplay        => string.IsNullOrWhiteSpace(Isp) ? "-" : Isp;
        public string OrgDisplay        => string.IsNullOrWhiteSpace(Org)        ? "-" : Org;
        public string ReverseDnsDisplay => string.IsNullOrWhiteSpace(ReverseDns) ? "-" : ReverseDns;

        public string ManualSeverityTooltip =>
            IsKnownScanner
                ? "Scanner de recherche légitime (identifié via reverse DNS ou liste de scanners connus)"
                : HasManualSeverity
                    ? $"Sévérité forcée manuellement" +
                      (ManualSeveritySetAt.HasValue
                          ? $" le {ManualSeveritySetAt.Value.ToLocalTime():dd/MM/yyyy HH:mm}"
                          : "") +
                      ". Cliquez sur « Changer sévérité » pour modifier."
                    : $"Sévérité : {Severity}";
    }

    public class ConnectionRow
    {
        public DateTime Timestamp       { get; set; }
        public string TimestampText     => Timestamp.ToString("HH:mm:ss");
        public string Protocol          { get; set; } = "";
        public string LocalEndpoint     { get; set; } = "";
        public string RemoteEndpoint    { get; set; } = "";
        public int Pid                  { get; set; }
        public string ProcessName       { get; set; } = "";
    }

    public class GroupedAlertRow
    {
        public DateTime FirstSeen               { get; set; }
        public DateTime LastSeen                { get; set; }
        public string LastSeenText              => LastSeen.ToLocalTime().ToString("dd/MM HH:mm:ss");
        public string FirstSeenText             => FirstSeen.ToLocalTime().ToString("dd/MM HH:mm:ss");
        public string Severity                  { get; set; } = "";
        public string Detectors                 { get; set; } = "";
        public string? RemoteIp                 { get; set; }
        public string Message                   { get; set; } = "";
        public int Count                        { get; set; }
        public string RemotePortsDisplay        { get; set; } = "-";
        public string? Details                  { get; set; }
        public int Pid                          { get; set; }
        public string? ProcessName              { get; set; }
        public string? ProcessPath              { get; set; }
        public string? TrustReason              { get; set; }
        public bool IsKnownScanner              { get; set; }
        public bool IsOutbound                  { get; set; }
        public string? Country                  { get; set; }    
        public string? CountryCode              { get; set; }    
        public string? Isp                      { get; set; }    
        public string? Org                      { get; set; }    
        public string? ReverseDns               { get; set; }
        public string Origin                    { get; set; } = "Unknown";
        public string Voie { get; set; } = "";
        public List<string> Voies { get; set; } = new();
        public int IpsumNiveau { get; set; }

        // Pastilles des tableaux (mêmes tons que les logos de la fiche).
        public Brush CouleurIpsum      => Pastilles.Ipsum(IpsumNiveau);
        public Brush CouleurVoie       => Pastilles.TonVoie(Severity);
        public Visibility VisWinDivert => Pastilles.VisVoie(Voies, "WinDivert");
        public Visibility VisEtw       => Pastilles.VisVoie(Voies, "ETW");
        public Brush RemplissageWinDivert => Pastilles.Remplissage(Voies, "WinDivert", Severity);
        public Brush RemplissageEtw       => Pastilles.Remplissage(Voies, "ETW", Severity);
        public Brush ContourPastille      => Pastilles.Contour;
        public string TooltipIpsum     => Pastilles.TooltipIpsum(IpsumNiveau);
        public string TooltipVoie      => Voies.Count > 0 ? "Voie : " + string.Join(", ", Voies) : "";
            
        public string TrafficDirectionIcon      => IsOutbound ? "→" : "←";
        public string TrafficDirectionTooltip   => IsOutbound ? "Trafic sortant" : "Trafic entrant";
        public string BadgeText                 => IsKnownScanner ? "Scanner" : Severity;
        public string PidDisplay                => Pid > 0 ? Pid.ToString() : "-";
        public string ProcessNameDisplay        => string.IsNullOrWhiteSpace(ProcessName) ? "-" : ProcessName;
        public string ProcessPathDisplay        => string.IsNullOrWhiteSpace(ProcessPath) ? "-" :
            ProcessPath.Length                 <= 60 ? ProcessPath : "…" + ProcessPath.Substring(ProcessPath.Length - 57);
        public string TrustReasonDisplay        => string.IsNullOrWhiteSpace(TrustReason) ? "-" : TrustReason;
        public string CountClass                =>  Count     >= 10 ? "c10" :
                                                    Count     >= 5  ? "c5"  :
                                                    Count     >= 2  ? "c2"  : "c1";

        public string DetailsDisplay
        {
            get
            {
                // Priorité au Message (plus informatif), puis Details en complément
                string combined;
                if (!string.IsNullOrWhiteSpace(Message) && !string.IsNullOrWhiteSpace(Details))
                    combined = $"{Message} — {Details}";
                else if (!string.IsNullOrWhiteSpace(Message))
                    combined = Message;
                else if (!string.IsNullOrWhiteSpace(Details))
                    combined = Details;
                else
                    return "-";

                return combined.Length <= 120
                    ? combined
                    : combined.Substring(0, 117) + "…";
            }
        }
        
        // Stub pour le SeverityBadgeTemplate (ne s'applique qu'aux IP bloquées)
        public bool HasManualSeverity => false;

        public string ManualSeverityTooltip =>
            IsKnownScanner
                ? "Scanner de recherche légitime"
                : $"Sévérité : {Severity}";
                
        public string CountryDisplay =>
            string.IsNullOrWhiteSpace(Country)     ? "-" :
            string.IsNullOrWhiteSpace(CountryCode) ? Country :
            $"{Country} ({CountryCode})";

        public string IspDisplay   => string.IsNullOrWhiteSpace(Isp)         ? "-" : Isp;
        public string OrgDisplay   => string.IsNullOrWhiteSpace(Org)         ? "-" : Org;
        public string ReverseDnsDisplay => string.IsNullOrWhiteSpace(ReverseDns) ? "-" : ReverseDns;                        
    }

    public class StatsIpRow
    {
        public string Ip                { get; set; } = "";
        public string CountryDisplay    { get; set; } = "-";
        public string Isp               { get; set; } = "-";
        public string SeverityDisplay   { get; set; } = "ok";
        public int Count                { get; set; }
        public string DetectorsDisplay  { get; set; } = "-";
        public DateTime LastSeen        { get; set; }
        public string LastSeenText => LastSeen.ToString("dd/MM HH:mm");
    }

    public class StatsIspRow
    {
        public string Isp               { get; set; } = "-";
        public string CountryDisplay    { get; set; } = "-";
        public int Count                { get; set; }
    }

    public class StatsCountryRow
    {
        public string CountryDisplay    { get; set; } = "";
        public int Count                { get; set; }
        public int DistinctIps          { get; set; }
    }   

    public class StatsDetectorRow
    {
        public string Detector { get; set; } = "";
        public int Count { get; set; }
    }
    
    public class PendingProcessRow
    {
        public string ProcessPath               { get; set; } = "";
        public string ProcessName               { get; set; } = "";
        public string? TrustReason              { get; set; }
        public string? RemoteIp                 { get; set; }
        public int RemotePort                   { get; set; }
        public int Pid                          { get; set; }
        public DateTime FirstSeen               { get; set; }
        public DateTime LastSeen                { get; set; }
        public int Count                        { get; set; }
        public string Severity                  { get; set; } = "";
        public string? Detector                 { get; set; }
        public bool IsOutbound                  { get; set; }
        public string Origin                    { get; set; } = "Unknown";
        
        public string TrafficDirectionIcon      => IsOutbound ? "→" : "←";
        public string TrafficDirectionTooltip   => IsOutbound ? "Trafic sortant" : "Trafic entrant";        
        public string LastSeenText              => LastSeen.ToLocalTime().ToString("dd/MM HH:mm:ss");
        public string FirstSeenText             => FirstSeen.ToLocalTime().ToString("dd/MM HH:mm:ss");
        public string PidDisplay                => Pid > 0 ? Pid.ToString() : "-";
        public string ProcessNameDisplay        => string.IsNullOrWhiteSpace(ProcessName) ? "-" : ProcessName;
        public string ProcessPathDisplay        => string.IsNullOrWhiteSpace(ProcessPath) ? "-" :
            ProcessPath.Length                 <= 60 ? ProcessPath : "…" + ProcessPath.Substring(ProcessPath.Length - 57);
        public string TrustReasonDisplay        => string.IsNullOrWhiteSpace(TrustReason) ? "-" : TrustReason;
        public string RemoteEndPoint            => $"{RemoteIp}:{RemotePort}";
        public string ProcessLookupUrl          => string.IsNullOrWhiteSpace(ProcessName) ? "" : $"https://www.google.com/search?q={Uri.EscapeDataString(ProcessName)}+exe+windows+process";
        public string CountClass                =>  Count >= 10 ? "c10" :
                                                    Count >= 5  ? "c5"  :
                                                    Count >= 2  ? "c2"  : "c1";
                                     
        // Stub pour le SeverityBadgeTemplate (ne s'applique qu'aux IP bloquées)
        public bool HasManualSeverity           => false;
        public string ManualSeverityTooltip     => $"Sévérité : {Severity} — processus non approuvé en attente d'examen";
        public bool IsKnownScanner              => false;
        public string BadgeText                 => Severity;                                             
    }
    
    public class BlockedIpRetryRow
    {
        public string Ip                        { get; set; } = "";
        public string OriginalDetector          { get; set; } = "-";
        public DateTime BlockedAt               { get; set; }
        public DateTime FirstRetryAt            { get; set; }
        public DateTime LastRetryAt             { get; set; }
        public int RetryCount                   { get; set; }
        public string Severity                  { get; set; } = "-";
        public string? Country                  { get; set; }
        public string? CountryCode              { get; set; }
        public string? Isp                      { get; set; }
        public string? Org                      { get; set; }   
        public string? ReverseDns               { get; set; }        
        public bool IsOutbound                  { get; set; }
        public string Origin                    { get; set; } = "Unknown";
        public string Voie { get; set; } = "";
        public List<string> Voies { get; set; } = new();
        public int IpsumNiveau { get; set; }

        // Pastilles des tableaux (mêmes tons que les logos de la fiche).
        public Brush CouleurIpsum      => Pastilles.Ipsum(IpsumNiveau);
        public Brush CouleurVoie       => Pastilles.TonVoie(Severity);
        public Visibility VisWinDivert => Pastilles.VisVoie(Voies, "WinDivert");
        public Visibility VisEtw       => Pastilles.VisVoie(Voies, "ETW");
        public Brush RemplissageWinDivert => Pastilles.Remplissage(Voies, "WinDivert", Severity);
        public Brush RemplissageEtw       => Pastilles.Remplissage(Voies, "ETW", Severity);
        public Brush ContourPastille      => Pastilles.Contour;
        public string TooltipIpsum     => Pastilles.TooltipIpsum(IpsumNiveau);
        public string TooltipVoie      => Voies.Count > 0 ? "Voie : " + string.Join(", ", Voies) : "";
        
        public string TrafficDirectionIcon      => IsOutbound ? "→" : "←";
        public string TrafficDirectionTooltip   => IsOutbound ? "Trafic sortant" : "Trafic entrant";

        public string CountryDisplay    =>
            string.IsNullOrWhiteSpace(Country)     ? "-" :
            string.IsNullOrWhiteSpace(CountryCode) ? Country :
            $"{Country} ({CountryCode})";

        public string IspDisplay                => string.IsNullOrWhiteSpace(Isp) ? "-" : Isp;
        public string OrgDisplay                => string.IsNullOrWhiteSpace(Org)        ? "-" : Org;
        public string ReverseDnsDisplay         => string.IsNullOrWhiteSpace(ReverseDns) ? "-" : ReverseDns;                
        public string BlockedAtText             => BlockedAt.ToString("dd/MM HH:mm:ss");
        public string FirstRetryAtText          => FirstRetryAt.ToString("dd/MM HH:mm:ss");
        public string LastRetryAtText           => LastRetryAt.ToString("dd/MM HH:mm:ss");

        public string CountClass                =>  RetryCount >= 10 ? "c10" :
                                                    RetryCount >= 5  ? "c5"  :
                                                    RetryCount >= 2  ? "c2"  : "c1";

        // Stubs pour le SeverityBadgeTemplate
        public bool IsKnownScanner              => false;
        public string BadgeText                 => Severity;
        public string? ManualSeverity           { get; set; }
        public DateTime? ManualSeveritySetAt    { get; set; }
        public bool HasManualSeverity           => !string.IsNullOrEmpty(ManualSeverity);
        public string ManualSeverityTooltip     => $"Sévérité : {Severity} — tentatives répétées sur IP déjà bloquée";
    }
    
    public class WhitelistEntryRow
    {
        public string Name          { get; set; } = "";
        public string Path          { get; set; } = "";
        public string? Sha256       { get; set; }
        public string? Publisher    { get; set; }
        public bool Enabled         { get; set; }

        /// <summary>Autorisé par son seul chemin : marqué pour qu'on sache quoi retirer.</summary>
        public bool ConfianceParChemin { get; set; }

        public string PublisherDisplay =>
            ConfianceParChemin
                ? "Autorisé par chemin"
                : (string.IsNullOrWhiteSpace(Publisher) ? "-" : Publisher);

        public string Sha256Display
        {
            get
            {
                if (string.IsNullOrWhiteSpace(Sha256)) return "-";
                return Sha256.Length <= 12 ? Sha256 : Sha256.Substring(0, 12) + "…";
            }
        }
    }
    
    public class AuditGroupedRow
    {
        public DateTime FirstSeen               { get; set; }
        public DateTime LastSeen                { get; set; }
        public int Count                        { get; set; }
        public string Severity                  { get; set; } = "";
        public string Source                    { get; set; } = "";
        public string? RemoteIp                 { get; set; }
        public int RemotePort                   { get; set; }
        public int LocalPort                    { get; set; }
        public int Pid                          { get; set; }
        public string? ProcessName              { get; set; }
        public string? ProcessPath              { get; set; }
        public string? TrustReason              { get; set; }
        public string? Details                  { get; set; }
        public bool IsKnownScanner              { get; set; }
        public string? Country                  { get; set; }
        public string? CountryCode              { get; set; }
        public string? Isp                      { get; set; }
        public string? Org                      { get; set; }    
        public string? ReverseDns               { get; set; }         
        public bool IsOutbound                  { get; set; }
        public string Origin                    { get; set; } = "Unknown";
        public string Voie { get; set; } = "";
        public List<string> Voies { get; set; } = new();
        public int IpsumNiveau { get; set; }

        // Pastilles des tableaux (mêmes tons que les logos de la fiche).
        public Brush CouleurIpsum      => Pastilles.Ipsum(IpsumNiveau);
        public Brush CouleurVoie       => Pastilles.TonVoie(Severity);
        public Visibility VisWinDivert => Pastilles.VisVoie(Voies, "WinDivert");
        public Visibility VisEtw       => Pastilles.VisVoie(Voies, "ETW");
        public Brush RemplissageWinDivert => Pastilles.Remplissage(Voies, "WinDivert", Severity);
        public Brush RemplissageEtw       => Pastilles.Remplissage(Voies, "ETW", Severity);
        public Brush ContourPastille      => Pastilles.Contour;
        public string TooltipIpsum     => Pastilles.TooltipIpsum(IpsumNiveau);
        public string TooltipVoie      => Voies.Count > 0 ? "Voie : " + string.Join(", ", Voies) : "";

        /// <summary>Liste de confiance à l'origine du retrait : Microsoft, Google, ou vide.</summary>
        public string? TrustedList              { get; set; }

        public string TrustedListDisplay        => string.IsNullOrWhiteSpace(TrustedList) ? "-" : TrustedList;
        
        public string TrafficDirectionIcon      => IsOutbound ? "→" : "←";
        public string TrafficDirectionTooltip   => IsOutbound ? "Trafic sortant" : "Trafic entrant";


        public string CountryDisplay =>
            string.IsNullOrWhiteSpace(Country)     ? "-" :
            string.IsNullOrWhiteSpace(CountryCode) ? Country :
            $"{Country} ({CountryCode})";

        public string IspDisplay                => string.IsNullOrWhiteSpace(Isp) ? "-" : Isp;        
        public string OrgDisplay                => string.IsNullOrWhiteSpace(Org)        ? "-" : Org;
        public string ReverseDnsDisplay         => string.IsNullOrWhiteSpace(ReverseDns) ? "-" : ReverseDns;
        public string FirstSeenText             => FirstSeen.ToString("dd/MM HH:mm:ss");
        public string LastSeenText              => LastSeen.ToString("dd/MM HH:mm:ss");
        public string PidDisplay                => Pid > 0 ? Pid.ToString() : "-";
        public string ProcessNameDisplay        => string.IsNullOrWhiteSpace(ProcessName) ? "-" : ProcessName;
        public string ProcessPathDisplay        => string.IsNullOrWhiteSpace(ProcessPath) ? "-" :
            ProcessPath.Length                 <= 60 ? ProcessPath : "…" + ProcessPath.Substring(ProcessPath.Length - 57);
        public string TrustReasonDisplay        => string.IsNullOrWhiteSpace(TrustReason) ? "-" : TrustReason;
        public string DetailsDisplay =>
            string.IsNullOrWhiteSpace(Details) ? "-" :
            Details.Length <= 120 ? Details : Details.Substring(0, 117) + "…";

        public string CountClass                =>  Count >= 10 ? "c10" :
                                                    Count >= 5  ? "c5"  :
                                                    Count >= 2  ? "c2"  : "c1";

        // Clé stable pour restaurer la sélection après refresh
        public string GroupKey =>
            $"{Pid}|{RemoteIp ?? ""}|{LocalPort}|{RemotePort}|{ProcessName ?? ""}";
            
        // Stub pour le SeverityBadgeTemplate (ne s'applique qu'aux IP bloquées)
        public bool HasManualSeverity => false;
        public string ManualSeverityTooltip =>
            IsKnownScanner
                ? "Scanner de recherche légitime (alerte ignorée)"
                : $"Sévérité : {Severity} (alerte ignorée)";
        public string BadgeText => IsKnownScanner ? "Scanner" : Severity;                    
    }
    
    public class StatsProcessRow
    {
        public string ProcessName       { get; set; } = "";
        public int Count                { get; set; }
    }

    public class StatsBucketRow
    {
        public DateTime BucketStart     { get; set; }
        public string   Label           { get; set; } = "";
        public int      Count           { get; set; }
        public int      CriticalCount   { get; set; }
    }

    public class StatsSeverityRow
    {
        public string Severity          { get; set; } = "";
        public int Count                { get; set; }
    }
    
    public class PatternRow
    {
        public string Value             { get; set; } = "";

    }

    /// <summary>Une ligne de la table « Protection des ports » (port, hôte autorisé).</summary>
    public class PortGuardRow
    {
        public string PortText { get; set; } = "";
        public string Hote     { get; set; } = "";
    }
    
    public class TrustedDeviceRow
    {
        public string Fingerprint       { get; set; } = "";
        public string UserAgent         { get; set; } = "";
        public DateTime CreatedAt       { get; set; }
        public DateTime ExpiresAt       { get; set; }

        public string UserAgentDisplay
        {
            get
            {
                if (string.IsNullOrWhiteSpace(UserAgent)) return "(inconnu)";

                // Simplifie le User-Agent pour l'affichage
                string ua = UserAgent;

                // Extrait navigateur + OS
                if (ua.Contains("Edg/"))         return "Edge — " + ExtractOS(ua);
                if (ua.Contains("Chrome/"))      return "Chrome — " + ExtractOS(ua);
                if (ua.Contains("Firefox/"))     return "Firefox — " + ExtractOS(ua);
                if (ua.Contains("Safari/") && !ua.Contains("Chrome")) return "Safari — " + ExtractOS(ua);
                if (ua.Contains("curl/"))        return "curl";

                return ua.Length <= 80 ? ua : ua.Substring(0, 77) + "…";
            }
        }

        private static string ExtractOS(string ua)
        {
            if (ua.Contains("Windows"))         return "Windows";
            if (ua.Contains("iPhone"))          return "iPhone";
            if (ua.Contains("iPad"))            return "iPad";
            if (ua.Contains("Android"))         return "Android";
            if (ua.Contains("Macintosh"))       return "macOS";
            if (ua.Contains("Linux"))           return "Linux";
            return "?";
        }

        public string CreatedAtDisplay => CreatedAt.ToLocalTime().ToString("dd/MM/yyyy HH:mm");
        public string ExpiresAtDisplay => ExpiresAt.ToLocalTime().ToString("dd/MM/yyyy HH:mm");
    }                            
}