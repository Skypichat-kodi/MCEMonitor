using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Windows.Forms;
using Timer = System.Windows.Forms.Timer;

namespace SystemMonitor.Tray
{
    /// <summary>
    /// Fenêtre des niveaux : huit cadrans posés sur le bureau, sans bordure, ancrés
    /// au coin inférieur droit.
    ///
    /// Elle s'agrandit vers le haut : c'est le bord bas qui reste fixe, pour que la
    /// fenêtre ne descende jamais sous la barre des tâches quand on ajoute une ligne.
    /// </summary>
    public sealed class FenetreNiveaux : Form
    {
        private const string PipeName = "MCEMonitor_SystemMonitorPipe";

        /// <summary>Même rythme que le service : interroger plus vite ne dirait rien de plus.</summary>
        private const int IntervalleMs = 2000;

        /// <summary>Maximum du cadran réseau : 250 Mo/s, soit 2 Gbit/s.</summary>
        private const double DebitMaxMo = 250;

        /// <summary>Bleu des deux cadrans réseau : ni vert, ni ambre, ni rouge.</summary>
        private static readonly Color BleuReseau = Color.FromArgb(0x58, 0xA6, 0xFF);

        /// <summary>Rayon des coins arrondis de la fenêtre.</summary>
        private const int RayonCoins = 10;

        /// <summary>Contour de la fenêtre : gris soutenu, sans être clair.</summary>
        private static readonly Color CouleurContour = Color.FromArgb(80, 80, 80);

        private readonly TableLayoutPanel _grille;
        private readonly Timer _minuteur;

        private readonly JaugeControl _cpu     = new() { Libelle = "CPU" };
        private readonly JaugeControl _cpuTemp = new() { Libelle = "CPU °C" };
        private readonly JaugeControl _gpu     = new() { Libelle = "GPU" };
        private readonly JaugeControl _gpuTemp = new() { Libelle = "GPU °C" };
        private readonly JaugeControl _vram    = new() { Libelle = "VRAM" };
        private readonly JaugeControl _ram     = new() { Libelle = "RAM" };
        private readonly JaugeControl _netDown = new() { Libelle = "↓ Mo/s", Maximum = DebitMaxMo, Unite = " Mo/s", Decimales = 1, CouleurFixe = BleuReseau };
        private readonly JaugeControl _netUp   = new() { Libelle = "↑ Mo/s", Maximum = DebitMaxMo, Unite = " Mo/s", Decimales = 1, CouleurFixe = BleuReseau };

        /// <summary>Coin inférieur droit mémorisé, mis à jour quand on déplace la fenêtre.</summary>
        public int? PositionX { get; private set; }
        public int? PositionY { get; private set; }

        private bool _deplacement;

        // Décalage entre le curseur et le coin de la fenêtre, en coordonnées écran.
        // Un delta relatif au contrôle ne marche pas : la fenêtre bouge sous le
        // curseur, et chaque mouvement se rajoute au précédent.
        private Point _decalageCurseur;

        public FenetreNiveaux()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar   = false;
            StartPosition   = FormStartPosition.Manual;
            BackColor       = Color.FromArgb(30, 30, 30);
            DoubleBuffered  = true;
            TopMost         = true;
            Padding         = new Padding(6);

            _grille = new TableLayoutPanel
            {
                Dock        = DockStyle.Fill,
                ColumnCount = 2,
                RowCount    = 0,
                BackColor   = Color.Transparent
            };

            _grille.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
            _grille.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));

            Controls.Add(_grille);

            // Quatre lignes, deux cadrans chacune. La méthode existe pour qu'ajouter
            // un module plus tard ne demande qu'un appel de plus.
            AjouterLigne(_cpu, _cpuTemp);
            AjouterLigne(_gpu, _gpuTemp);
            AjouterLigne(_vram, _ram);
            AjouterLigne(_netDown, _netUp);

            AjusterTaille();

            // Déplacement à la souris, sur toute la surface.
            MouseDown += DebutDeplacement;
            _grille.MouseDown += DebutDeplacement;

            foreach (Control c in _grille.Controls)
            {
                c.MouseDown += DebutDeplacement;
                c.MouseMove += DeplacementEnCours;
                c.MouseUp += FinDeplacement;
            }

            MouseMove += DeplacementEnCours;
            MouseUp += FinDeplacement;

            _minuteur = new Timer { Interval = IntervalleMs };
            _minuteur.Tick += (_, _) => Rafraichir();
        }

        /// <summary>
        /// Arrondit les coins de la fenêtre et redessine son contour. Sans région, une
        /// fenêtre sans bordure reste un rectangle aux angles vifs.
        /// </summary>
        private void AppliquerCoinsArrondis()
        {
            if (Width <= RayonCoins * 2 || Height <= RayonCoins * 2) return;

            using var chemin = CheminCoins();

            var ancienne = Region;
            Region = new Region(chemin);
            ancienne?.Dispose();
        }

        private System.Drawing.Drawing2D.GraphicsPath CheminCoins()
        {
            int r = RayonCoins;
            int l = Width - 1;
            int h = Height - 1;

            var chemin = new System.Drawing.Drawing2D.GraphicsPath();

            chemin.AddArc(0, 0, r, r, 180, 90);
            chemin.AddArc(l - r, 0, r, r, 270, 90);
            chemin.AddArc(l - r, h - r, r, r, 0, 90);
            chemin.AddArc(0, h - r, r, r, 90, 90);
            chemin.CloseFigure();

            return chemin;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);

            try
            {
                e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;

                // Le contour est trace a l interieur de la region, sinon il est rogne.
                using var chemin = CheminCoins();
                using var stylo = new Pen(CouleurContour, 1f);
                e.Graphics.DrawPath(stylo, chemin);
            }
            catch (Exception ex)
            {
                // Meme raison que dans les jauges : une surface invalide ne doit pas
                // faire tomber la fenetre en pleine peinture.
                Journal.Noter("FenetreNiveaux.OnPaint", ex);
            }
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            AppliquerCoinsArrondis();
            Invalidate();
        }

        /// <summary>Ajoute une ligne de deux cadrans et fait grandir la fenêtre vers le haut.</summary>
        private void AjouterLigne(JaugeControl gauche, JaugeControl droite)
        {
            int ligne = _grille.RowCount;
            _grille.RowStyles.Add(new RowStyle(SizeType.Absolute, 116f));

            foreach (var (jauge, colonne) in new[] { (gauche, 0), (droite, 1) })
            {
                jauge.Dock = DockStyle.Fill;
                jauge.Margin = new Padding(2);
                _grille.Controls.Add(jauge, colonne, ligne);
            }

            _grille.RowCount = ligne + 1;
        }

        /// <summary>
        /// Hauteur déduite du nombre de lignes. Le bord bas reste fixe : la fenêtre
        /// grandit vers le haut, jamais vers la barre des tâches.
        /// </summary>
        private void AjusterTaille()
        {
            int hauteur = (int)(_grille.RowCount * 116) + Padding.Vertical + 4;
            int largeur = 220;

            var ecran = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1080);

            int bas = Top + Height;
            bool premierAffichage = Height <= 0 || !Visible;

            Width  = largeur;
            Height = hauteur;

            if (premierAffichage)
            {
                // Position mémorisée si elle tient encore dans l'écran.
                if (PositionX.HasValue && PositionY.HasValue)
                {
                    Left = PositionX.Value;
                    Top  = PositionY.Value;
                    return;
                }

                Left  = ecran.Right - largeur - 12;
                Top   = ecran.Bottom - hauteur - 12;
                return;
            }

            Top = bas - hauteur;   // le bas ne bouge pas
        }

        // ------------------------------------------------------------
        //  Déplacement
        // ------------------------------------------------------------
        private void DebutDeplacement(object? sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;

            var source = sender as Control ?? this;

            _deplacement = true;
            _decalageCurseur = PointToClient(source.PointToScreen(e.Location));
        }

        private void DeplacementEnCours(object? sender, MouseEventArgs e)
        {
            if (!_deplacement) return;

            var source = sender as Control ?? this;
            var curseur = source.PointToScreen(e.Location);

            Location = new Point(curseur.X - _decalageCurseur.X,
                                 curseur.Y - _decalageCurseur.Y);
        }

        private void FinDeplacement(object? sender, MouseEventArgs e)
        {
            if (!_deplacement) return;

            _deplacement = false;
            PositionX = Left;
            PositionY = Top;
        }

        // ------------------------------------------------------------
        //  Cycle de vie
        // ------------------------------------------------------------
        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);

            Rafraichir();
            _minuteur.Start();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _minuteur.Stop();
            _minuteur.Dispose();
            base.OnFormClosed(e);
        }

        // ------------------------------------------------------------
        //  Lecture des mesures
        // ------------------------------------------------------------
        private void Rafraichir()
        {
            string? json = LireSnapshot();
            if (json == null) return;

            try
            {
                using var doc = JsonDocument.Parse(json);
                var racine = doc.RootElement;

                // --- CPU ---
                if (racine.TryGetProperty("cpu", out var cpu))
                {
                    _cpu.Valeur = LireDouble(cpu, "usagePercent");
                    AffecterTemperature(_cpuTemp, cpu);
                }

                // --- GPU : le premier de la liste ---
                if (racine.TryGetProperty("gpus", out var gpus) &&
                    gpus.ValueKind == JsonValueKind.Array && gpus.GetArrayLength() > 0)
                {
                    var gpu = gpus[0];

                    _gpu.Valeur = LireDouble(gpu, "usagePercent");
                    AffecterTemperature(_gpuTemp, gpu);

                    double utilise = LireDouble(gpu, "vramUsedMB");
                    double total   = LireDouble(gpu, "vramTotalMB");

                    if (total > 0)
                    {
                        _vram.Indisponible = false;
                        _vram.Valeur = utilise / total * 100.0;
                    }
                    else
                    {
                        _vram.Indisponible = true;
                    }
                }
                else
                {
                    _gpu.Indisponible = true;
                    _gpuTemp.Indisponible = true;
                    _vram.Indisponible = true;
                }

                // --- RAM ---
                if (racine.TryGetProperty("ram", out var ram))
                    _ram.Valeur = LireDouble(ram, "usagePercent");

                // --- Réseau : somme des cartes, octets par seconde convertis en Mo/s ---
                double descendant = 0, montant = 0;

                if (racine.TryGetProperty("networks", out var reseaux) &&
                    reseaux.ValueKind == JsonValueKind.Array)
                {
                    foreach (var carte in reseaux.EnumerateArray())
                    {
                        descendant += LireDouble(carte, "downloadKBps");
                        montant    += LireDouble(carte, "uploadKBps");
                    }
                }

                _netDown.Indisponible = false;
                _netUp.Indisponible   = false;

                // Le capteur Throughput de LibreHardwareMonitor rend des octets par
                // seconde, pas des Ko/s, malgre le nom DownloadKBps du champ.
                const double OctetsParMo = 1024.0 * 1024.0;

                _netDown.Valeur = descendant / OctetsParMo;
                _netUp.Valeur   = montant / OctetsParMo;
            }
            catch
            {
                // Mesure illisible : on garde l'affichage précédent.
            }
        }

        /// <summary>Température nullable : absente sans PawnIO ni LibreHardwareMonitor.</summary>
        private static void AffecterTemperature(JaugeControl jauge, JsonElement source)
        {
            if (source.TryGetProperty("temperature", out var t) &&
                t.ValueKind == JsonValueKind.Number)
            {
                jauge.Indisponible = false;
                jauge.Valeur = t.GetDouble();
            }
            else
            {
                jauge.Indisponible = true;
            }
        }

        private static double LireDouble(JsonElement source, string nom)
        {
            if (!source.TryGetProperty(nom, out var v)) return 0;
            if (v.ValueKind != JsonValueKind.Number) return 0;

            return v.GetDouble();
        }

        private static string? LireSnapshot()
        {
            try
            {
                using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut);
                client.Connect(1000);

                if (!client.IsConnected) return null;

                byte[] commande = Encoding.UTF8.GetBytes("get-snapshot");
                client.Write(commande, 0, commande.Length);
                client.Flush();

                // Lecture en boucle : le instantané dépasse largement un tampon.
                using var memoire = new System.IO.MemoryStream();
                byte[] tampon = new byte[16384];

                while (true)
                {
                    int lus = client.Read(tampon, 0, tampon.Length);
                    if (lus <= 0) break;

                    memoire.Write(tampon, 0, lus);

                    if (lus < tampon.Length) break;
                }

                if (memoire.Length == 0) return null;

                return Encoding.UTF8.GetString(memoire.ToArray());
            }
            catch
            {
                return null;
            }
        }
    }
}
