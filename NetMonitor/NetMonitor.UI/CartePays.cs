using System;
using System.Linq;
using System.Windows;
using System.Windows.Media;

namespace NetMonitor.UI
{
    /// <summary>
    /// La carte de fond de la fiche d'IP : le pays de l'adresse dans son voisinage
    /// (projection équirectangulaire), estompée derrière le globe.
    ///
    /// Même source que le globe (countries.geojson déjà embarqué) : ce sont les
    /// mêmes polygones, vus à plat. Le pays cible prend la couleur de la sévérité,
    /// les autres restent en gris très pâle ; un masque de fondu efface la carte
    /// à gauche, derrière le texte du pays, pour ne pas gêner la lecture.
    /// </summary>
    public sealed class CartePays : FrameworkElement
    {
        private readonly bool _clair = GestionnaireTheme.ThemeChoisi() == GestionnaireTheme.Clair;

        private string _code = "";
        private string _nom  = "";
        private Color _fondCible  = Color.FromRgb(0xc0, 0x39, 0x2b);
        private Color _traitCible = Color.FromRgb(0xff, 0x7b, 0x6b);

        public CartePays()
        {
            IsHitTestVisible = false;
            SnapsToDevicePixels = true;

            // Le fondu : transparent sous le texte (à gauche), plein derrière le globe.
            OpacityMask = new LinearGradientBrush(
                new GradientStopCollection
                {
                    new GradientStop(Color.FromArgb(0, 0, 0, 0), 0.0),
                    new GradientStop(Color.FromArgb(255, 0, 0, 0), 0.5),
                    new GradientStop(Color.FromArgb(255, 0, 0, 0), 1.0),
                },
                new Point(0, 0), new Point(1, 0));

            SizeChanged += (_, _) => InvalidateVisual();
        }

        /// <summary>Le pays à montrer et la couleur de la sévérité.</summary>
        public void Definir(string? code, string? nom, string? severite)
        {
            _code = (code ?? "").Trim().ToUpperInvariant();
            _nom  = (nom ?? "").Trim();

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
                    _fondCible  = Color.FromRgb(0x2e, 0x7d, 0x32);
                    _traitCible = Color.FromRgb(0x6c, 0xcb, 0x5f);
                    break;
            }

            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            var monde = GlobePays.Monde;
            double w = ActualWidth, h = ActualHeight;
            if (monde == null || w <= 0 || h <= 0) return;

            var cible = monde.FirstOrDefault(p => GlobePays.Correspond(p, _code, _nom));
            double lonC = cible?.CentreLon ?? 0;
            double latC = cible?.CentreLat ?? 20;

            // Fenêtre centrée sur le pays. À latitude élevée, un degré de longitude est
            // bien plus court qu'un degré de latitude : sans ce facteur (cos de la
            // latitude), la carte apparaissait écrasée à plat.
            double lonSpan = 56;
            double cosLat = Math.Max(0.25, Math.Cos(latC * Math.PI / 180.0));

            // Un grand pays (les États-Unis, la Russie…) dépasse la fenêtre par défaut
            // de 56° : on l'élargit pour qu'il y tienne entier. La boîte englobante se
            // lit sur son plus grand anneau — la métropole, pas l'Alaska ni les îles
            // lointaines.
            if (cible != null)
            {
                double minLonT = double.MaxValue, maxLonT = double.MinValue;
                double minLatT = double.MaxValue, maxLatT = double.MinValue;
                double aireMax = -1;

                foreach (var anneau in cible.Anneaux)
                {
                    if (anneau.Lon.Length < 3) continue;

                    double aMinLon = anneau.Lon.Min(), aMaxLon = anneau.Lon.Max();
                    double aMinLat = anneau.Lat.Min(), aMaxLat = anneau.Lat.Max();
                    double aire = (aMaxLon - aMinLon) * (aMaxLat - aMinLat);

                    if (aire > aireMax)
                    {
                        aireMax = aire;
                        minLonT = aMinLon; maxLonT = aMaxLon;
                        minLatT = aMinLat; maxLatT = aMaxLat;
                    }
                }

                if (aireMax > 0)
                {
                    const double marge = 1.2;
                    double lonNeeded = (maxLonT - minLonT) * marge;
                    double latNeeded = (maxLatT - minLatT) * marge * w / (cosLat * h);

                    lonSpan = Math.Max(lonSpan, Math.Max(lonNeeded, latNeeded));
                }
            }

            double latSpan = lonSpan * cosLat * h / w;

            double latMax = latC + latSpan / 2;
            double latMin = latC - latSpan / 2;
            if (latMin < -84) { latMin = -84; latMax = latMin + latSpan; }
            if (latMax > 84)  { latMax = 84;  latMin = latMax - latSpan; }

            double lonMin = lonC - lonSpan / 2;
            double lonMax = lonMin + lonSpan;

            double X(double lon) => (lon - lonMin) / lonSpan * w;
            double Y(double lat) => (latMax - lat) / latSpan * h;

            // Couleurs : la terre très pâle, le pays cible en couleur de sévérité.
            Color fondTerre  = _clair ? Color.FromArgb(0x1E, 0x1B, 0x1B, 0x1B) : Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF);
            Color traitTerre = _clair ? Color.FromArgb(0x30, 0x1B, 0x1B, 0x1B) : Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF);

            var pbTerre = new SolidColorBrush(fondTerre);
            var pcTerre = new Pen(new SolidColorBrush(traitTerre), 0.6);
            var pbCible = new SolidColorBrush(Color.FromArgb(0x99, _fondCible.R, _fondCible.G, _fondCible.B));
            var pcCible = new Pen(new SolidColorBrush(_traitCible), 1);

            dc.PushClip(new RectangleGeometry(new Rect(0, 0, w, h)));

            foreach (var pays in monde)
            {
                // Hors de la fenêtre : inutile de construire le polygone.
                double pMinLon = double.MaxValue, pMaxLon = double.MinValue;
                double pMinLat = double.MaxValue, pMaxLat = double.MinValue;

                foreach (var a in pays.Anneaux)
                {
                    for (int i = 0; i < a.Lon.Length; i++)
                    {
                        if (a.Lon[i] < pMinLon) pMinLon = a.Lon[i];
                        if (a.Lon[i] > pMaxLon) pMaxLon = a.Lon[i];
                        if (a.Lat[i] < pMinLat) pMinLat = a.Lat[i];
                        if (a.Lat[i] > pMaxLat) pMaxLat = a.Lat[i];
                    }
                }

                if (pMaxLon < lonMin || pMinLon > lonMax || pMaxLat < latMin || pMinLat > latMax) continue;

                bool estCible = GlobePays.Correspond(pays, _code, _nom);

                var geo = new StreamGeometry { FillRule = FillRule.EvenOdd };
                using (var ctx = geo.Open())
                {
                    foreach (var anneau in pays.Anneaux)
                    {
                        if (anneau.Lon.Length < 3) continue;

                        bool ouvert = false;

                        for (int i = 0; i < anneau.Lon.Length; i++)
                        {
                            double lon = anneau.Lon[i];
                            double lat = anneau.Lat[i];

                            // Saut du méridien 180 : pas de trait à travers la carte.
                            if (i > 0 && Math.Abs(lon - anneau.Lon[i - 1]) > 180)
                                ouvert = false;

                            var pt = new Point(X(lon), Y(lat));

                            if (!ouvert)
                            {
                                ctx.BeginFigure(pt, isFilled: true, isClosed: true);
                                ouvert = true;
                            }
                            else
                            {
                                ctx.LineTo(pt, isStroked: true, isSmoothJoin: false);
                            }
                        }
                    }
                }
                geo.Freeze();

                dc.DrawGeometry(estCible ? pbCible : pbTerre, estCible ? pcCible : pcTerre, geo);
            }

            dc.Pop();

            // L'ombre portée : une ellipse sombre sous le globe, qui s'efface en douceur.
            // Elle ne fait pas le tour de la sphère — elle est projetée vers le bas,
            // comme une ombre au sol.
            double cxGlobe = w - 115;   // globe 190 px, à 20 px du bord droit
            double cyGlobe = h / 2;

            var ombre = new RadialGradientBrush
            {
                GradientOrigin = new Point(0.5, 0.5),
                Center         = new Point(0.5, 0.5),
                RadiusX        = 0.5,
                RadiusY        = 0.5
            };
            ombre.GradientStops.Add(new GradientStop(Color.FromArgb(0x80, 0, 0, 0), 0.0));
            ombre.GradientStops.Add(new GradientStop(Color.FromArgb(0x40, 0, 0, 0), 0.75));
            ombre.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0, 0, 0), 1.0));
            ombre.Freeze();

            // Centrée au bas de la sphère (rayon ~93) : seule la moitié basse dépasse
            // de dessous le globe, et la carte s'y assombrit.
            dc.DrawEllipse(ombre, null, new Point(cxGlobe, cyGlobe + 88), 88, 18);
        }
    }
}
