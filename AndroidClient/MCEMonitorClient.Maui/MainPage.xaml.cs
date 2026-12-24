using System.Reflection;
using System.Collections.ObjectModel;
using MCEMonitorClient.Maui.Pages;
using MCEMonitorClient.Maui.Services;
using MCEMonitorClient.Maui.ViewModels;
using CommunityToolkit.Maui.Views;
using MCEMonitorClient.Shared.Models;
using CommunityToolkit.Maui;
#if ANDROID
using MCEMonitorClient.Maui.Platforms.Android.Services;
#endif

namespace MCEMonitorClient.Maui;

public partial class MainPage : ContentPage
{
    private const string PrefKeyServiceRunning = "service_running";

    private readonly ObservableCollection<ServerItemViewModel> _servers = new();
    private bool _serviceRunning;
    private IDispatcherTimer? _refreshTimer;

    public MainPage()
    {
        InitializeComponent();
        serversList.ItemsSource = _servers;
        _serviceRunning = Preferences.Get(PrefKeyServiceRunning, false);

        // --- Mise à jour dynamique de la version ---
        var assembly = System.Reflection.Assembly.GetExecutingAssembly();
        string fullVersion = assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>()
            .FirstOrDefault()?.InformationalVersion ?? "Inconnue";

        // GitVersion ajoute souvent des métadonnées après '+' (ex: "1.2.3+5.Branch.main.Sha.abc")
        // On coupe pour n'afficher que la partie lisible
        int plusIndex = fullVersion.IndexOf('+');
        string version = plusIndex > 0 ? fullVersion.Substring(0, plusIndex) : fullVersion;

        lblAppVersion.Text = $"v{version}";
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();

        if (_servers.Count == 0)
            await LoadServersAsync();

        UpdateServiceStatus();
        RefreshStatusColors();

        _refreshTimer = Dispatcher.CreateTimer();
        _refreshTimer.Interval = TimeSpan.FromSeconds(2);
        _refreshTimer.Tick += (s, e) => RefreshStatusColors();
        _refreshTimer.Start();
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        _refreshTimer?.Stop();
        _refreshTimer = null;
    }

    private async Task LoadServersAsync()
    {
        _servers.Clear();
        var config = await ConfigService.LoadAsync();
        foreach (var s in config.Servers)
            _servers.Add(new ServerItemViewModel(s));

        TrierServeurs();
    }

    /// <summary>
    /// Ordonne la liste : les serveurs en défaut d'abord, ceux qui répondent ensuite,
    /// enfin les injoignables. Un serveur désactivé termine la liste.
    /// </summary>
    private void TrierServeurs()
    {
        if (_servers.Count < 2) return;

        var cible = _servers
            .OrderBy(RangServeur)
            .ThenBy(vm => vm.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        // On ne reconstruit que si l ordre change vraiment : sinon la liste sauterait
        // à chaque rafraîchissement, toutes les deux secondes.
        if (cible.SequenceEqual(_servers)) return;

        _servers.Clear();
        foreach (var vm in cible)
            _servers.Add(vm);
    }

    /// <summary>
    /// Rang de tri : 0 critical, 1 warning, 2 en ligne, 3 injoignable, 4 désactivé.
    /// Critical passe avant warning : les deux demandent attention, mais pas au même point.
    /// </summary>
    private static int RangServeur(ServerItemViewModel vm)
    {
        if (!vm.Server.Enabled) return 4;

        return PollingState.GetStatus(vm.Server.Id) switch
        {
            "critical" => 0,
            "warning"  => 1,
            "ok"       => 2,
            _          => 3
        };
    }

    private void RefreshStatusColors()
    {
        foreach (var vm in _servers)
        {
            if (!vm.Server.Enabled)
            {
                vm.StatusColor = Color.FromArgb("#4C4C4C");
                continue;
            }

            string status = PollingState.GetStatus(vm.Server.Id);

            vm.StatusColor = status switch
            {
                "ok"       => Color.FromArgb("#6CCB5F"),
                "warning"  => Color.FromArgb("#FFB900"),
                "critical" => Color.FromArgb("#FF6347"),
                "offline"  => Color.FromArgb("#888888"),
                _          => Color.FromArgb("#4C4C4C")
            };
        }

        // L ordre suit l état : un serveur tombe, il remonte dans la liste.
        TrierServeurs();
    }

    private void UpdateServiceStatus()
    {
        btnToggleService.Text = _serviceRunning ? "Arrêter" : "Démarrer";
        btnToggleService.BackgroundColor = _serviceRunning
            ? Color.FromArgb("#F44336")
            : Color.FromArgb("#4CAF50");

        lblServiceStatus.Text = _serviceRunning
            ? $"Service actif — {_servers.Count} serveur(s)"
            : "Service arrêté";
    }

    private ServerItemViewModel? GetSelected()
    {
        return _servers.FirstOrDefault(s => s.IsSelected);
    }

    /// <summary>
    /// Retient un serveur et retire la marque des autres. Le CollectionView est en
    /// SelectionMode=None : c'est le modèle qui porte l'état, afin d'éviter la
    /// surbrillance native d'Android.
    /// </summary>
    private void SelectServer(ServerItemViewModel vm)
    {
        foreach (var s in _servers)
            s.IsSelected = ReferenceEquals(s, vm);
    }

    private async void OnAddClicked(object sender, EventArgs e)
    {
        var page = new ServerEditPage(null);
        await Navigation.PushModalAsync(page);

        // Rafraîchir au retour
        page.Disappearing += async (_, __) => await LoadServersAsync();
    }

    private async void OnOptionsClicked(object sender, EventArgs e)
    {
        var page = new SettingsPage();
        await Navigation.PushModalAsync(page);

        // Rafraîchir au retour : un import dans les Réglages peut avoir remplacé la
        // liste des serveurs (l'import n'était pris en compte qu'au redémarrage).
        page.Disappearing += async (_, __) =>
        {
            await LoadServersAsync();
            UpdateServiceStatus();
            RefreshStatusColors();
        };
    }

    private async void OnToggleServiceClicked(object sender, EventArgs e)
    {
    #if ANDROID
        var ctx = Android.App.Application.Context;

        if (_serviceRunning)
        {
            ServiceHelper.Stop(ctx);
            _serviceRunning = false;
        }
        else
        {
            ServiceHelper.Start(ctx);
            _serviceRunning = true;
        }

        Preferences.Set(PrefKeyServiceRunning, _serviceRunning);
        UpdateServiceStatus();
    #endif
        await Task.CompletedTask;
    }

    private async void OnServerTapped(object sender, TappedEventArgs e)
    {
        if (sender is not Border border || border.BindingContext is not ServerItemViewModel vm)
            return;

        SelectServer(vm);

        // Déterminer si le serveur est online (état connu du dernier poll)
        string knownStatus = PollingState.GetStatus(vm.Server.Id);
        bool online = knownStatus != "offline" && knownStatus != "unknown";

        // Afficher la popup
        var popup = new Pages.ServerActionsPopup(vm.Name, vm.Server.ServiceType, online);
        await this.ShowPopupAsync(popup);

        // Traiter l'action choisie
        switch (popup.SelectedAction)
        {
            case "Consulter":
                await ConsumeServerAsync(vm);
                break;
            case "Modifier":
                await EditServerAsync(vm);
                break;
            case "Supprimer":
                await DeleteServerAsync(vm);
                break;
            // "" (Annuler) ou null : rien
        }
    }
    
    private async Task ConsumeServerAsync(ServerItemViewModel vm)
    {
        // Vérification fraîche (l'état de la popup peut être obsolète de quelques secondes)
        bool online = await IsServerReachableAsync(vm.Server);

        if (!online)
        {
            await DisplayAlert(
                "Serveur hors ligne",
                $"« {vm.Name} » ne répond plus. Vérifiez la connexion réseau.",
                "OK");
            return;
        }

        // Navigation
        string route = Pages.ServerDetailRouter.GetRouteForService(vm.Server.ServiceType, vm.Server.Id);

        if (!string.IsNullOrEmpty(route))
        {
            await Shell.Current.GoToAsync(route);
        }
        else
        {
            await DisplayAlert(
                "Bientôt disponible",
                $"La page de détail pour « {vm.Server.ServiceType} » n'est pas encore disponible.",
                "OK");
        }
    }

    private async Task<bool> IsServerReachableAsync(ServerEntry server)
    {
        if (server == null || string.IsNullOrWhiteSpace(server.FullUrl))
            return false;

        try
        {
            using var http = new System.Net.Http.HttpClient
            {
                Timeout = TimeSpan.FromSeconds(5)
            };

            if (!string.IsNullOrEmpty(server.Username))
            {
                string raw = $"{server.Username}:{server.Password}";
                string b64 = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(raw));
                http.DefaultRequestHeaders.Authorization =
                    new System.Net.Http.Headers.AuthenticationHeaderValue("Basic", b64);
            }

            using var resp = await http.GetAsync($"{server.FullUrl}/api/summary");
            return resp.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    private async Task EditServerAsync(ServerItemViewModel vm)
    {
        var page = new ServerEditPage(vm.Server);
        await Navigation.PushModalAsync(page);

        // Rafraîchir au retour
        page.Disappearing += async (_, __) => await LoadServersAsync();
    }

    private async Task DeleteServerAsync(ServerItemViewModel vm)
    {
        bool ok = await DisplayAlert(
            "Confirmation",
            $"Supprimer le serveur \"{vm.Name}\" ?",
            "Oui", "Non");

        if (!ok) return;

        var config = await ConfigService.LoadAsync();
        var toRemove = config.Servers.FirstOrDefault(s => s.Id == vm.Server.Id);
        if (toRemove != null)
        {
            config.Servers.Remove(toRemove);
            await ConfigService.SaveAsync(config);
            await LoadServersAsync();
            RefreshStatusColors();
        }
    }
}