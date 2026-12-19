using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace NetMonitor.UI
{
    /// <summary>
    /// Un globe sombre, vu de l'extérieur (projection orthographique), avec les pays
    /// dessinés en polygones. Le pays demandé est peint en rouge, et la sphère tourne
    /// doucement jusqu'à lui.
    ///
    /// Les données viennent de countries.geojson (Natural Earth), déjà embarqué dans
    /// ProgramData pour la carte de la page web : rien de plus à télécharger.
    /// </summary>
    public sealed class GlobePays : FrameworkElement
    {
        private const double Deg = Math.PI / 180.0;

        // ─── Le monde, chargé une fois pour toute l'application ───
        private static List<Pays>? _monde;
        private static string _codeCible = "";
        private static string _nomCible  = "";

        /// <summary>Le monde chargé, partagé avec la carte de fond (CartePays).</summary>
        internal static List<Pays>? Monde => _monde;

        // Couleurs du pays cible, selon la sévérité — les mêmes tons que le fond
        // de la fiche : rouge pour du critique, orange pour un avertissement, vert
        // pour du sûr.
        private static Color _fondCible  = Color.FromRgb(0xc0, 0x39, 0x2b);
        private static Color _traitCible = Color.FromRgb(0xff, 0x7b, 0x6b);

        // ─── Vue courante ───
        private double _lon0, _lat0;
        private double _lonDepart, _latDepart, _lonArrivee, _latArrivee;
        private DispatcherTimer? _minuteur;
        private readonly Stopwatch _chrono = new();
        private readonly bool _clair = GestionnaireTheme.ThemeChoisi() == GestionnaireTheme.Clair;
        private const double DureeMs = 900;

        static GlobePays()
        {
            ChargerMonde();
        }

        public GlobePays()
        {
            SnapsToDevicePixels = true;
            SizeChanged += (_, _) => InvalidateVisual();
        }

        /// <summary>
        /// Oriente la sphère vers un pays. Code ISO à deux lettres en priorité,
        /// nom du pays en secours si le code manque.
        /// </summary>
        public void CentrerSur(string? code, string? nom, string? severite = null)
        {
            _codeCible = (code ?? "").Trim().ToUpperInvariant();
            _nomCible  = (nom ?? "").Trim();

            switch (severite)
            {
                // Rien de connu : on garde la couleur précédente plutôt que d'inventer
                // un vert qui laisserait croire à une adresse sûre.
                case null:
                case "":
                    break;

                case "Critical":
                case "High":
                    _fondCible  = Color.FromRgb(0xc0, 0x39, 0x2b);
                    _traitCible = Color.FromRgb(0xff, 0x7b, 0x6b);
                    break;

                case "Warning":
                case "Info":
                case "ToCheck":
                    _fondCible  = Color.FromRgb(0xc8, 0x7a, 0x1a);
                    _traitCible = Color.FromRgb(0xff, 0xc1, 0x4d);
                    break;

                default:
                    // Safe, Whitelisted, Trusted, Bot, Crawler — ou rien de connu.
                    _fondCible  = Color.FromRgb(0x2e, 0x7d, 0x32);
                    _traitCible = Color.FromRgb(0x6c, 0xcb, 0x5f);
                    break;
            }

            var cible = _monde?.FirstOrDefault(p => Correspond(p, _codeCible, _nomCible));

            _lonDepart   = _lon0;
            _latDepart   = _lat0;

            if (cible != null)
            {
                _lonArrivee = cible.CentreLon;
                _latArrivee = Math.Max(-65.0, Math.Min(65.0, cible.CentreLat));
            }
            else
            {
                _lonArrivee = 0;
                _latArrivee = 15;
            }

            // Le tour le plus court : une différence de longitude ramenée dans [-180, 180].
            double delta = _lonArrivee - _lonDepart;
            while (delta > 180)  delta -= 360;
            while (delta < -180) delta += 360;
            _lonArrivee = _lonDepart + delta;

            _chrono.Restart();
            _minuteur ??= new DispatcherTimer(DispatcherPriority.Render)
            {
                Interval = TimeSpan.FromMilliseconds(16)
            };

            _minuteur.Tick -= SurTic;
            _minuteur.Tick += SurTic;
            _minuteur.Start();

            InvalidateVisual();
        }

        private void SurTic(object? sender, EventArgs e)
        {
            double t = Math.Min(1.0, _chrono.Elapsed.TotalMilliseconds / DureeMs);

            // Accélère puis freine : easeInOutQuad.
            double e2 = t < 0.5 ? 2 * t * t : 1 - Math.Pow(-2 * t + 2, 2) / 2;

            _lon0 = _lonDepart + (_lonArrivee - _lonDepart) * e2;
            _lat0 = _latDepart + (_latArrivee - _latDepart) * e2;

            InvalidateVisual();

            if (t >= 1.0)
                _minuteur?.Stop();
        }

        // ════════════════════════════════════════════════════════════
        //  Dessin
        // ════════════════════════════════════════════════════════════

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            if (w <= 0 || h <= 0) return;

            double cx = w / 2, cy = h / 2;
            double r  = Math.Min(w, h) / 2 - 2;

            // La sphère : un dégradé du bleu nuit au noir en thème sombre, du bleu
            // clair au blanc en thème clair — toujours éclairée vers le haut à gauche.
            var fond = new RadialGradientBrush
            {
                GradientOrigin = new Point(0.35, 0.35),
                Center         = new Point(0.5, 0.5),
                RadiusX        = 0.65,
                RadiusY        = 0.65
            };
            if (_clair)
            {
                fond.GradientStops.Add(new GradientStop(Color.FromRgb(0xE8, 0xF1, 0xFA), 0));
                fond.GradientStops.Add(new GradientStop(Color.FromRgb(0xD3, 0xE2, 0xF2), 0.55));
                fond.GradientStops.Add(new GradientStop(Color.FromRgb(0xB8, 0xCC, 0xE0), 1));
            }
            else
            {
                fond.GradientStops.Add(new GradientStop(Color.FromRgb(0x1a, 0x33, 0x66), 0));
                fond.GradientStops.Add(new GradientStop(Color.FromRgb(0x0c, 0x1a, 0x38), 0.55));
                fond.GradientStops.Add(new GradientStop(Color.FromRgb(0x00, 0x00, 0x00), 1));
            }

            dc.DrawEllipse(fond, null, new Point(cx, cy), r, r);

            if (_monde == null || _monde.Count == 0)
            {
                dc.DrawEllipse(null, new Pen(Brushes.DimGray, 1), new Point(cx, cy), r, r);
                return;
            }

            var crayonPays   = new Pen(new SolidColorBrush(_clair ? Color.FromRgb(0x8E, 0x99, 0xA6) : Color.FromRgb(0x3a, 0x41, 0x49)), 0.6);
            var crayonCible  = new Pen(new SolidColorBrush(_traitCible), 1.0);
            var pinceauPays  = new SolidColorBrush(_clair ? Color.FromRgb(0xC2, 0xCB, 0xD6) : Color.FromRgb(0x24, 0x2b, 0x34));
            var pinceauCible = new SolidColorBrush(_fondCible);

            crayonPays.Freeze();
            crayonCible.Freeze();
            pinceauPays.Freeze();
            pinceauCible.Freeze();

            foreach (var pays in _monde)
            {
                bool estCible = Correspond(pays, _codeCible, _nomCible);
                var geo = Projeter(pays, cx, cy, r);
                if (geo == null) continue;

                dc.DrawGeometry(estCible ? pinceauCible : pinceauPays,
                                estCible ? crayonCible : crayonPays, geo);
            }

            // Le limbe : un liséré discret qui détache la sphère du fond.
            dc.DrawEllipse(null, new Pen(new SolidColorBrush(_clair ? Color.FromRgb(0xA8, 0xB4, 0xC2) : Color.FromRgb(0x39, 0x40, 0x48)), 1),
                           new Point(cx, cy), r, r);
        }

        /// <summary>
        /// Projette un pays sur la sphère vue de l'extérieur.
        //
        /// Un polygone à moitié de l'autre côté du limbe est coupé : on garde les
        /// points visibles, et on referme le morceau en glissant le long du limbe
        /// plutôt qu'en le tranchant par une corde.
        /// </summary>
        private StreamGeometry? Projeter(Pays pays, double cx, double cy, double r)
        {
            var geo = new StreamGeometry { FillRule = FillRule.EvenOdd };
            var ctx = geo.Open();

            bool quelqueChose = false;

            foreach (var anneau in pays.Anneaux)
            {
                // Morceaux visibles d'un même anneau : ce qui passe derrière la sphère
                // est sauté, et chaque morceau reste une figure à part.
                var morceaux = new List<List<Point>>();
                List<Point>? courant = null;

                for (int i = 0; i < anneau.Lon.Length; i++)
                {
                    if (ProjeterPoint(anneau.Lon[i], anneau.Lat[i],
                                      out double sx, out double sy, out _, cx, cy, r))
                    {
                        courant ??= new List<Point>();
                        courant.Add(new Point(sx, sy));
                    }
                    else
                    {
                        if (courant != null && courant.Count >= 2) morceaux.Add(courant);
                        courant = null;
                    }
                }

                if (courant != null && courant.Count >= 2) morceaux.Add(courant);

                foreach (var morceau in morceaux)
                {
                    quelqueChose = true;

                    ctx.BeginFigure(morceau[0], isFilled: true, isClosed: true);
                    ctx.PolyLineTo(morceau.Skip(1).ToList(), isStroked: true, isSmoothJoin: false);
                }
            }

            ctx.Close();
            return quelqueChose ? geo : null;
        }

        /// <summary>Vrai si le point (longitude, latitude) est sur l'hémisphère visible.</summary>
        private bool ProjeterPoint(double lon, double lat, out double x, out double y, out double z,
                                   double cx, double cy, double r)
        {
            double l = (lon - _lon0) * Deg;
            double p = lat * Deg;
            double p0 = _lat0 * Deg;

            z = Math.Sin(p0) * Math.Sin(p) + Math.Cos(p0) * Math.Cos(p) * Math.Cos(l);

            x = r * Math.Cos(p) * Math.Sin(l);
            y = -r * (Math.Cos(p0) * Math.Sin(p) - Math.Sin(p0) * Math.Cos(p) * Math.Cos(l));

            x += cx;
            y += cy;

            return z > 0;
        }

        // ════════════════════════════════════════════════════════════
        //  Les données
        // ════════════════════════════════════════════════════════════

        internal sealed class Anneau
        {
            public double[] Lon = Array.Empty<double>();
            public double[] Lat = Array.Empty<double>();
        }

        internal sealed class Pays
        {
            public string Code = "";
            public string Nom  = "";
            public List<Anneau> Anneaux = new();
            public double CentreLon, CentreLat;
        }

        internal static bool Correspond(Pays p, string code, string nom)
            => (code.Length > 0 && p.Code.Equals(code, StringComparison.OrdinalIgnoreCase))
            || (nom.Length > 0 && p.Nom.Equals(nom, StringComparison.OrdinalIgnoreCase));

        private static void ChargerMonde()
        {
            try
            {
                string chemin = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                    "MCEMonitor", "Data", "countries.geojson");

                if (!File.Exists(chemin)) return;

                using var doc = JsonDocument.Parse(File.ReadAllText(chemin));
                if (!doc.RootElement.TryGetProperty("features", out var features)) return;

                var liste = new List<Pays>();

                foreach (var f in features.EnumerateArray())
                {
                    if (!f.TryGetProperty("properties", out var props)) continue;
                    if (!f.TryGetProperty("geometry", out var geo)) continue;

                    string? code = GetStr(props, "ISO_A2_EH");
                    if (string.IsNullOrWhiteSpace(code) || code == "-99")
                        code = GetStr(props, "ISO_A2");
                    if (code == "-99") code = "";

                    var pays = new Pays
                    {
                        Code = code ?? "",
                        Nom  = GetStr(props, "ADMIN") ?? GetStr(props, "NAME") ?? ""
                    };

                    string type = GetStr(geo, "type") ?? "";
                    if (!geo.TryGetProperty("coordinates", out var coords)) continue;

                    if (type == "Polygon")
                    {
                        foreach (var ring in coords.EnumerateArray())
                            AjouterAnneau(pays, ring);
                    }
                    else if (type == "MultiPolygon")
                    {
                        foreach (var poly in coords.EnumerateArray())
                            foreach (var ring in poly.EnumerateArray())
                                AjouterAnneau(pays, ring);
                    }

                    if (pays.Anneaux.Count == 0) continue;

                    CalculerCentre(pays);
                    liste.Add(pays);
                }

                _monde = liste;
            }
            catch
            {
                // Fichier absent ou illisible : on dessine une sphère vide.
            }
        }

        private static string? GetStr(JsonElement parent, string prop)
        {
            if (parent.ValueKind != JsonValueKind.Object) return null;
            if (!parent.TryGetProperty(prop, out var el)) return null;
            return el.ValueKind == JsonValueKind.String ? el.GetString() : null;
        }

        private static void AjouterAnneau(Pays pays, JsonElement ring)
        {
            var lons = new List<double>();
            var lats = new List<double>();

            foreach (var pt in ring.EnumerateArray())
            {
                if (pt.GetArrayLength() < 2) continue;
                lons.Add(pt[0].GetDouble());
                lats.Add(pt[1].GetDouble());
            }

            if (lons.Count >= 3)
                pays.Anneaux.Add(new Anneau { Lon = lons.ToArray(), Lat = lats.ToArray() });
        }

        /// <summary>
        /// Centre du pays : la moyenne des points de son anneau le plus grand
        /// (la métropole, pas l'île lointaine qui tirait le centre vers la mer).
        /// </summary>
        private static void CalculerCentre(Pays pays)
        {
            Anneau? plusGrand = null;
            double aireMax = -1;

            foreach (var a in pays.Anneaux)
            {
                double minLon = a.Lon.Min(), maxLon = a.Lon.Max();
                double minLat = a.Lat.Min(), maxLat = a.Lat.Max();
                double aire = (maxLon - minLon) * (maxLat - minLat);

                if (aire > aireMax) { aireMax = aire; plusGrand = a; }
            }

            if (plusGrand == null || plusGrand.Lon.Length == 0) return;

            pays.CentreLon = plusGrand.Lon.Average();
            pays.CentreLat = plusGrand.Lat.Average();
        }
    }
}
