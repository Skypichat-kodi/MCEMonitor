using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Windows.Forms;
using MCEMonitor.Languages;
using System.Collections.Generic;
using Timer = System.Windows.Forms.Timer;

namespace SystemMonitor.Tray
{
    public class TrayApplicationContext : ApplicationContext
    {
        private NotifyIcon trayIcon      = null!;   
        private Timer      watchdog      = null!;   
        private Timer      severityTimer = null!;   
        private Timer?     startupTimer;         

        private Icon _defaultIcon  = null!;         
        private Icon _warningIcon  = null!;         
        private Icon _criticalIcon = null!;         
        private System.Media.SoundPlayer? _criticalPlayer;
        private System.Media.SoundPlayer? _warningPlayer;     

        private string _currentSeverity = "";

        // Fenêtre des niveaux, créée à la demande et gardée ensuite : la masquer
        // plutôt que la détruire évite de reconstruire ses huit cadrans.
        private FenetreNiveaux? _niveaux;
        private readonly PreferencesTray _preferences = PreferencesTray.Charger();

        private ToolStripMenuItem? _miAfficherNiveaux;
        private ToolStripMenuItem? _miToujoursVisible;

        private int _startupCheckCount = 0;

        private const string PIPE_NAME = "MCEMonitor_SystemMonitorPipe";

        // ------------------------------------------------------------
        //  Chargement des icônes (embedded resources)
        // ------------------------------------------------------------
        private void LoadIcons()
        {
            _defaultIcon = EmbeddedResourceLoader.LoadIcon("SystemMonitor.ico") ?? SystemIcons.Application;
            _warningIcon = EmbeddedResourceLoader.LoadPngAsIcon("warning.png") ?? _defaultIcon;
            _criticalIcon = EmbeddedResourceLoader.LoadPngAsIcon("critical.png") ?? _defaultIcon;
        }

        // ------------------------------------------------------------
        //  Chargement des sons (embedded resources)
        // ------------------------------------------------------------
        private void LoadSounds()
        {
            _criticalPlayer = EmbeddedResourceLoader.LoadSound("alarm.wav");
            _warningPlayer = EmbeddedResourceLoader.LoadSound("warning.wav");
        }
        
        public TrayApplicationContext()
        {
            LoadIcons();
            LoadSounds();
            InitializeTray();
        }

        // ------------------------------------------------------------
        //  Initialisation du Tray
        // ------------------------------------------------------------
        private void InitializeTray()
        {
            trayIcon = new NotifyIcon()
            {
                Icon = _defaultIcon,
                Visible = true,
                Text = "SystemMonitor"
            };

            // Clic gauche / double-clic ? ouvrir le popup des problèmes
            trayIcon.DoubleClick += (s, e) => ShowProblemsPopup();
            trayIcon.MouseClick += (s, e) =>
            {
                if (e.Button == MouseButtons.Left)
                    ShowProblemsPopup();
            };

            // Menu contextuel
            var menu = new ContextMenuStrip();
            menu.Items.Add(LanguageManager.Get("Ouvrir SystemMonitor") ?? "Ouvrir SystemMonitor", null, (s, e) => OpenSystemMonitorUI());
            menu.Items.Add(LanguageManager.Get("Ouvrir MCEMonitor") ?? "Ouvrir MCEMonitor", null, (s, e) => OpenMCEMonitor());
            menu.Items.Add(new ToolStripSeparator());

            _miAfficherNiveaux = new ToolStripMenuItem(
                LanguageManager.Get("Afficher les niveaux") ?? "Afficher les niveaux")
            {
                Checked = _preferences.AfficherNiveaux,
                CheckOnClick = false
            };
            _miAfficherNiveaux.Click += (s, e) => BasculerNiveaux();
            menu.Items.Add(_miAfficherNiveaux);

            _miToujoursVisible = new ToolStripMenuItem(
                LanguageManager.Get("Toujours visible") ?? "Toujours visible")
            {
                Checked = _preferences.ToujoursVisible,
                CheckOnClick = false
            };
            _miToujoursVisible.Click += (s, e) => BasculerToujoursVisible();
            menu.Items.Add(_miToujoursVisible);

            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(LanguageManager.Get("Quitter") ?? "Quitter", null, (s, e) => Exit());
            trayIcon.ContextMenuStrip = menu;

            // Watchdog (5s)
            watchdog = new Timer();
            watchdog.Interval = 15000;
            watchdog.Tick += Watchdog_Tick;
            watchdog.Start();

            // Vérification sévérité (30s)
            severityTimer = new Timer();
            severityTimer.Interval = 30000;
            severityTimer.Tick += SeverityTimer_Tick;
            severityTimer.Start();

            // Phase de démarrage : check toutes les 5s pendant 60s
            _startupCheckCount = 0;

            startupTimer = new Timer();
            startupTimer.Interval = 5000;
            startupTimer.Tick += (s, e) =>
            {
                _startupCheckCount++;
                CheckSeverity();

                if (_startupCheckCount >= 12)
                {
                    startupTimer?.Stop();
                    startupTimer?.Dispose();
                    startupTimer = null;
                }
            };
            startupTimer.Start();

            // Ouverture différée : au moment du constructeur, la boucle de messages
            // n est pas encore lancée et une fenêtre affichée ici ne serait pas peinte.
            if (_preferences.AfficherNiveaux)
            {
                var ouverture = new Timer { Interval = 600 };
                ouverture.Tick += (s, e) =>
                {
                    ouverture.Stop();
                    ouverture.Dispose();
                    BasculerNiveaux();
                };
                ouverture.Start();
            }
        }

        // ------------------------------------------------------------
        //  Fenêtre des niveaux
        // ------------------------------------------------------------
        private void BasculerNiveaux()
        {
            _preferences.AfficherNiveaux = !_preferences.AfficherNiveaux;

            if (_miAfficherNiveaux != null)
                _miAfficherNiveaux.Checked = _preferences.AfficherNiveaux;

            if (_preferences.AfficherNiveaux)
            {
                if (_niveaux == null || _niveaux.IsDisposed)
                    _niveaux = new FenetreNiveaux();

                _niveaux.TopMost = _preferences.ToujoursVisible;
                _niveaux.Show();
                _niveaux.BringToFront();
            }
            else
            {
                MemoriserPositionNiveaux();
                _niveaux?.Hide();
            }

            _preferences.Enregistrer();
        }

        private void BasculerToujoursVisible()
        {
            _preferences.ToujoursVisible = !_preferences.ToujoursVisible;

            if (_miToujoursVisible != null)
                _miToujoursVisible.Checked = _preferences.ToujoursVisible;

            if (_niveaux != null && !_niveaux.IsDisposed)
                _niveaux.TopMost = _preferences.ToujoursVisible;

            _preferences.Enregistrer();
        }

        /// <summary>Reprend le coin mémorisé par la fenêtre avant de la cacher ou de quitter.</summary>
        private void MemoriserPositionNiveaux()
        {
            if (_niveaux == null || _niveaux.IsDisposed) return;

            _preferences.PositionX = _niveaux.PositionX;
            _preferences.PositionY = _niveaux.PositionY;
        }

        // ------------------------------------------------------------
        //  Timer de sévérité
        // ------------------------------------------------------------
        private void SeverityTimer_Tick(object? sender, EventArgs e)
        {
            CheckSeverity();
        }

        private void CheckSeverity()
        {
            try
            {
                string? severity = GetWorstSeverity();

                if (severity == null)
                    return;

                if (severity == _currentSeverity)
                    return;

                if (trayIcon != null && trayIcon.Visible)
                {
                    trayIcon.Icon = severity switch
                    {
                        "critical" => _criticalIcon,
                        "warning" => _warningIcon,
                        _ => _defaultIcon
                    };

                    trayIcon.Text = severity switch
                    {
                        "critical" => "SystemMonitor - Alerte critique",
                        "warning" => "SystemMonitor - Avertissement",
                        _ => "SystemMonitor"
                    };

                    // Son uniquement lors d'une transition vers un état d'alerte.
                    // On ne joue rien au premier check (démarrage), ni au retour à "ok".
                    if (!string.IsNullOrEmpty(_currentSeverity))
                    {
                        if (severity == "critical")
                        {
                            PlayCriticalAlarm();
                        }
                        else if (severity == "warning")
                        {
                            PlayWarningAlarm();
                        }
                    }

                    _currentSeverity = severity;
                }
            }
            catch { }
        }

        // ------------------------------------------------------------
        //  Requête IPC : get-problems ? liste des problèmes
        // ------------------------------------------------------------
        private List<ProblemInfo> GetProblems()
        {
            try
            {
                using var client = new NamedPipeClientStream(".", PIPE_NAME, PipeDirection.InOut);

                client.Connect(1000);

                if (!client.IsConnected)
                    return new List<ProblemInfo>();

                byte[] cmdBytes = Encoding.UTF8.GetBytes("get-problems");
                client.Write(cmdBytes, 0, cmdBytes.Length);
                client.Flush();

                byte[] buffer = new byte[16384];
                using var mem = new MemoryStream();

                while (true)
                {
                    int bytesRead = client.Read(buffer, 0, buffer.Length);
                    if (bytesRead <= 0)
                        break;

                    mem.Write(buffer, 0, bytesRead);
                }

                string json = Encoding.UTF8.GetString(mem.ToArray());

                if (string.IsNullOrWhiteSpace(json))
                    return new List<ProblemInfo>();

                var problems = JsonSerializer.Deserialize<List<ProblemInfo>>(json,
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

                return problems ?? new List<ProblemInfo>();
            }
            catch
            {
                return new List<ProblemInfo>();
            }
        }
        
        // ------------------------------------------------------------
        //  Requête IPC : get-status ? worstSeverity
        // ------------------------------------------------------------
        private string? GetWorstSeverity()
        {
            try
            {
                using var client = new NamedPipeClientStream(".", PIPE_NAME, PipeDirection.InOut);

                client.Connect(1000);

                if (!client.IsConnected)
                    return null;

                byte[] cmdBytes = Encoding.UTF8.GetBytes("get-status");
                client.Write(cmdBytes, 0, cmdBytes.Length);
                client.Flush();

                byte[] buffer = new byte[8192];
                int bytesRead = client.Read(buffer, 0, buffer.Length);

                if (bytesRead <= 0)
                    return null;

                string json = Encoding.UTF8.GetString(buffer, 0, bytesRead);

                using var doc = JsonDocument.Parse(json);

                if (doc.RootElement.TryGetProperty("worstSeverity", out var sev))
                    return sev.GetString() ?? "ok";

                return "ok";
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Acquitte un crash auprès du service : il quitte les alertes du Tray sans
        /// quitter l'historique. Le service cesse de le signaler, et l'icône est
        /// relue aussitôt pour retomber sans attendre le prochain passage du minuteur.
        /// </summary>
        private void AcknowledgeBsod(ProblemInfo probleme)
        {
            try
            {
                using var client = new NamedPipeClientStream(".", PIPE_NAME, PipeDirection.InOut);

                client.Connect(1500);
                if (!client.IsConnected) return;

                string commande = $"ack-bsod {probleme.Timestamp.Ticks}|{probleme.Target}";
                byte[] octets = Encoding.UTF8.GetBytes(commande);

                client.Write(octets, 0, octets.Length);
                client.Flush();

                byte[] buffer = new byte[1024];
                client.Read(buffer, 0, buffer.Length);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[TRAY] Acquittement BSOD : " + ex.Message);
                return;
            }

            CheckSeverity();   // l'icône retombe tout de suite
        }

        // ------------------------------------------------------------
        //  Ouvrir MCEMonitor
        // ------------------------------------------------------------
        private void OpenMCEMonitor()
        {
            try
            {
                string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                string exePath = Path.Combine(programFiles, "MCEMonitor", "MCEMonitor.exe");

                if (!File.Exists(exePath))
                {
                    string programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
                    exePath = Path.Combine(programFilesX86, "MCEMonitor", "MCEMonitor.exe");
                }

                if (!File.Exists(exePath))
                {
                    MessageBox.Show(
                        "MCEMonitor.exe est introuvable dans Program Files.",
                        LanguageManager.Get("Erreur") ?? "Erreur",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Error
                    );
                    return;
                }

                Process.Start(new ProcessStartInfo
                {
                    FileName = exePath,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                MessageBox.Show((LanguageManager.Get("Impossible d'ouvrir MCEMonitor :") ?? "Impossible d'ouvrir MCEMonitor :") + " " + ex.Message);
            }
        }

        // ------------------------------------------------------------
        //  Ouvrir SystemMonitor.UI directement
        // ------------------------------------------------------------
        private void OpenSystemMonitorUI()
        {
            try
            {
                string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                string exePath = Path.Combine(programFiles, "MCEMonitor", "SystemMonitor.UI.exe");

                if (!File.Exists(exePath))
                {
                    string programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
                    exePath = Path.Combine(programFilesX86, "MCEMonitor", "SystemMonitor.UI.exe");
                }

                if (!File.Exists(exePath))
                {
                    MessageBox.Show(
                        "SystemMonitor.UI.exe est introuvable dans Program Files.",
                        LanguageManager.Get("Erreur") ?? "Erreur",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Error
                    );
                    return;
                }

                Process.Start(new ProcessStartInfo
                {
                    FileName = exePath,
                    Arguments = "--from-mcem",
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                MessageBox.Show((LanguageManager.Get("Impossible d'ouvrir SystemMonitor.UI :") ?? "Impossible d'ouvrir SystemMonitor.UI :") + " " + ex.Message);
            }
        }

        // ------------------------------------------------------------
        //  Watchdog
        // ------------------------------------------------------------
        private void Watchdog_Tick(object? sender, EventArgs e)
        {
            bool serviceRunning = Process.GetProcessesByName("SystemMonitor.Service").Any();

            if (!serviceRunning)
            {
                trayIcon.Visible = false;
                trayIcon.Dispose();
                Application.Exit();
            }
        }

        // ------------------------------------------------------------
        //  Quitter
        // ------------------------------------------------------------
        private void Exit()
        {
            // La fenetre des niveaux se ferme avec le Tray, et sa position est retenue.
            MemoriserPositionNiveaux();

            if (_niveaux != null && !_niveaux.IsDisposed)
            {
                _niveaux.Close();
                _niveaux = null;
            }

            _preferences.Enregistrer();

            // 1. Envoyer "shutdown" au service via IPC
            try
            {
                using var client = new NamedPipeClientStream(".", PIPE_NAME, PipeDirection.Out);
                client.Connect(1000);

                using var writer = new StreamWriter(client);
                writer.WriteLine("shutdown");
                writer.Flush();

                Thread.Sleep(800);
            }
            catch { }

            // 2. Si le service tourne encore ? kill
            for (int i = 0; i < 20; i++)
            {
                if (Process.GetProcessesByName("SystemMonitor.Service").Length == 0)
                    break;
                Thread.Sleep(100);
            }

            foreach (var p in Process.GetProcessesByName("SystemMonitor.Service"))
            {
                try { p.Kill(); } catch { }
            }

            // 3. Fermer SystemMonitor.UI s'il tourne
            foreach (var p in Process.GetProcessesByName("SystemMonitor.UI"))
            {
                try { p.Kill(); } catch { }
            }

            // 4. Fermer le Tray
            trayIcon.Visible = false;
            trayIcon.Dispose();
            Application.Exit();
        }
        
        // ------------------------------------------------------------
        //  Afficher le popup des problèmes
        // ------------------------------------------------------------
        private void ShowProblemsPopup()
        {
            try
            {
                var problems = GetProblems();

                var popup = new ProblemsPopupForm(problems);

                popup.OnOpenSystemMonitor += () => OpenSystemMonitorUI();
                popup.OnOpenMCEMonitor += () => OpenMCEMonitor();
                popup.OnQuit += () => Exit();
                popup.OnAcknowledgeBsod += AcknowledgeBsod;

                // Nettoyage automatique à la fermeture
                popup.FormClosed += (s, e) => popup.Dispose();

                popup.ShowAtTrayPosition();
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    "Erreur lors de l'ouverture du popup : " + ex.Message,
                    LanguageManager.Get("Erreur") ?? "Erreur",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error
                );
            }
        }
        
        // ------------------------------------------------------------
        //  Alarme CRITIQUE : sirène + double bip final, 3 répétitions
        //  - Si alarm.wav existe, il est joué 3 fois
        //  - Sinon, sirène synthétisée via Console.Beep (thread séparé)
        // ------------------------------------------------------------
        private void PlayCriticalAlarm()
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    if (_criticalPlayer != null)
                    {
                        for (int i = 0; i < 3; i++)
                        {
                            _criticalPlayer.PlaySync();
                            Thread.Sleep(150);
                        }
                        return;
                    }

                    // Sirène : montée 700 -> 1800 Hz puis descente, x3
                    for (int rep = 0; rep < 3; rep++)
                    {
                        for (int f = 700; f <= 1800; f += 80)
                            Console.Beep(f, 35);

                        for (int f = 1800; f >= 700; f -= 80)
                            Console.Beep(f, 35);

                        // petit silence entre les cycles
                        Thread.Sleep(120);
                    }

                    // coup de grâce : 3 bips stridents qui se suivent
                    Console.Beep(2200, 250);
                    Console.Beep(1100, 250);
                    Console.Beep(2200, 250);
                    Console.Beep(1100, 400);
                }
                catch { /* ignore */ }
            });
        }

        // ------------------------------------------------------------
        //  Alarme WARNING : plus discrète que le critique
        //  - Si warning.wav existe, joué une fois
        //  - Sinon, double bip court
        // ------------------------------------------------------------
        private void PlayWarningAlarm()
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    if (_warningPlayer != null)
                    {
                        _warningPlayer.PlaySync();
                        return;
                    }

                    // 2 bips courts, moins agressifs que la sirène critique
                    Console.Beep(1200, 150);
                    Thread.Sleep(80);
                    Console.Beep(1200, 150);
                }
                catch { /* ignore */ }
            });
        }                
    }
}