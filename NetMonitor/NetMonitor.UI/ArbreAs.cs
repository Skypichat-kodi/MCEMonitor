using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Media;

namespace NetMonitor.UI
{
    /// <summary>
    /// L'arbre du réseau (AS) de la fiche d'IP : des boîtes arrondies reliées par
    /// des courbes, à la manière de la carte « Connectivity » d'ipinfo.
    ///
    /// Trois ou quatre rangées empilées, de haut en bas :
    ///   amonts des amonts → amonts → ce réseau → avals.
    /// Chaque rangée montre au plus MaxBoites réseaux ; au-delà, une boîte en
    /// pointillés « +N autres » dit combien il en manque. Dessiné dans OnRender,
    /// comme GlobePays : pas de Canvas, pas de contrôle par boîte.
    /// </summary>
    public sealed class ArbreAs : FrameworkElement
    {
        private const int MaxBoites = 4;        // boîtes réelles par rangée (+ la boîte « +N »)
        private const double LabelW = 96;       // colonne des étiquettes, à gauche
        private const double Gap = 8;
        private const double BoxH = 38;
        private const double GapCouche = 36;

        private readonly bool _clair = GestionnaireTheme.ThemeChoisi() == GestionnaireTheme.Clair;

        private AsInfoDto? _as;
        private readonly List<Noeud> _noeuds = new();
        private readonly List<Lien> _liens = new();
        private readonly List<Etiquette> _etiquettes = new();
        private double _hauteur;

        private sealed class Noeud
        {
            public double X, Y, L, H;
            public string Ligne1 = "";
            public string Ligne2 = "";
            public bool Plus;
            public bool Centre;
        }

        private sealed class Lien
        {
            public Noeud De = null!;
            public Noeud Vers = null!;
            public bool Amont;
        }

        private sealed class Etiquette
        {
            public string Texte = "";
            public double Y;
        }

        /// <summary>Donne l'AS à dessiner (ou null) et redemande la mesure.</summary>
        public void Definir(AsInfoDto? a)
        {
            _as = a;
            InvalidateMeasure();
            InvalidateVisual();
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            double w = availableSize.Width;
            if (double.IsInfinity(w) || double.IsNaN(w) || w < 200) w = 620;

            Construire(w);
            return new Size(w, _hauteur);
        }

        private void Construire(double w)
        {
            _noeuds.Clear();
            _liens.Clear();
            _etiquettes.Clear();
            _hauteur = 0;

            var a = _as;
            if (a == null) return;

            var amonts = (a.Amonts ?? new List<AsVoisinDto>()).Take(MaxBoites).ToList();
            var avals  = (a.Avals  ?? new List<AsVoisinDto>()).Take(MaxBoites).ToList();

            // ── Les amonts des amonts : l'union des listes de nos amonts ──
            var sous = new List<AsVoisinDto>();
            var vus = new HashSet<int>();
            var aretes = new List<(int Sous, int Parent)>();

            foreach (var am in amonts)
            {
                if (am.Amonts == null) continue;
                foreach (var s in am.Amonts)
                {
                    if (vus.Add(s.Asn)) sous.Add(s);
                    aretes.Add((s.Asn, am.Asn));
                }
            }

            var sousAffiches = sous.Take(MaxBoites).ToList();

            // ── Les rangées ──
            var c0 = new List<Noeud>();
            foreach (var s in sousAffiches) c0.Add(CreerBoite(s));
            if (sous.Count > MaxBoites) c0.Add(CreerPlus(sous.Count - MaxBoites));

            var c1 = new List<Noeud>();
            foreach (var am in amonts) c1.Add(CreerBoite(am));
            if (a.NombreAmonts > amonts.Count) c1.Add(CreerPlus(a.NombreAmonts - amonts.Count));

            var centre = new Noeud
            {
                Ligne1 = string.IsNullOrWhiteSpace(a.Nom) ? "AS" + a.Asn : a.Nom,
                Ligne2 = "AS" + a.Asn,
                Centre = true
            };
            var c2 = new List<Noeud> { centre };

            var c3 = new List<Noeud>();
            foreach (var av in avals) c3.Add(CreerBoite(av));
            if (a.NombreAvals > avals.Count) c3.Add(CreerPlus(a.NombreAvals - avals.Count));

            // Seules les rangées non vides prennent de la place.
            var rangees = new List<(string Label, List<Noeud> Nodes)>();
            if (c0.Count > 0) rangees.Add(("AMONTS DES AMONTS", c0));
            if (c1.Count > 0) rangees.Add(("AMONTS", c1));
            rangees.Add(("CE RÉSEAU", c2));
            if (c3.Count > 0) rangees.Add(("AVALS", c3));

            // ── La largeur commune des boîtes ──
            int nMax = rangees.Max(r => r.Nodes.Count);
            double dispo = Math.Max(80, w - LabelW);
            double boxW = Math.Min(160, (dispo - (nMax - 1) * Gap) / nMax);
            // La boîte « ce réseau » prend horizontalement la largeur de son nom
            // (dans la limite de la place disponible) : le nom complet de l'AS y tient.
            double centreW = Math.Min(dispo, Math.Max(boxW, centre.Ligne1.Length * 6.8 + 20));

            // ── Placement ──
            double y = 0;
            foreach (var (label, nodes) in rangees)
            {
                int n = nodes.Count;
                double bw = nodes[0].Centre ? centreW : boxW;
                double total = n * bw + (n - 1) * Gap;
                double x0 = LabelW + (dispo - total) / 2;

                for (int i = 0; i < n; i++)
                {
                    nodes[i].X = x0 + i * (bw + Gap);
                    nodes[i].Y = y;
                    nodes[i].L = bw;
                    nodes[i].H = BoxH;
                    _noeuds.Add(nodes[i]);
                }

                _etiquettes.Add(new Etiquette { Texte = label, Y = y + BoxH / 2 });
                y += BoxH + GapCouche;
            }
            _hauteur = y - GapCouche;

            // ── Les liens ──
            foreach (var (asnSous, asnParent) in aretes)
            {
                var de = c0.FirstOrDefault(n => !n.Plus && n.Ligne2 == "AS" + asnSous);
                var vers = c1.FirstOrDefault(n => !n.Plus && n.Ligne2 == "AS" + asnParent);
                if (de != null && vers != null && !_liens.Any(l => l.De == de && l.Vers == vers))
                    _liens.Add(new Lien { De = de, Vers = vers, Amont = true });
            }

            foreach (var am in c1)
                if (!am.Plus) _liens.Add(new Lien { De = am, Vers = centre, Amont = true });

            foreach (var av in c3)
                if (!av.Plus) _liens.Add(new Lien { De = centre, Vers = av, Amont = false });
        }

        private static Noeud CreerBoite(AsVoisinDto v)
        {
            bool sansNom = string.IsNullOrWhiteSpace(v.Nom);
            return new Noeud
            {
                Ligne1 = sansNom ? "AS" + v.Asn : v.Nom,
                Ligne2 = sansNom ? "" : "AS" + v.Asn
            };
        }

        private static Noeud CreerPlus(int n)
            => new() { Ligne1 = "+" + n, Ligne2 = "autres", Plus = true };

        // ════════════════════════════════════════════════════════════════
        //  Dessin
        // ════════════════════════════════════════════════════════════════

        protected override void OnRender(DrawingContext dc)
        {
            if (_noeuds.Count == 0) return;

            double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

            // Palette : sombre par défaut, éclaircie pour le thème clair.
            Color cFondBoite  = _clair ? Color.FromRgb(0xEA, 0xF3, 0xFB) : Color.FromRgb(0x1F, 0x2C, 0x3C);
            Color cBordBoite  = _clair ? Color.FromRgb(0x7F, 0xB3, 0xD8) : Color.FromRgb(0x46, 0x60, 0x7A);
            Color cNom        = _clair ? Color.FromRgb(0x10, 0x2A, 0x43) : Color.FromRgb(0xE6, 0xED, 0xF5);
            Color cAsn        = _clair ? Color.FromRgb(0x48, 0x65, 0x81) : Color.FromRgb(0x93, 0xA7, 0xBC);
            Color cCentreFond = _clair ? Color.FromRgb(0x1F, 0x2E, 0x45) : Color.FromRgb(0x1B, 0x3A, 0x5C);
            Color cCentreBord = _clair ? Color.FromRgb(0x1F, 0x2E, 0x45) : Color.FromRgb(0x4C, 0xC2, 0xFF);
            Color cCentreAsn  = _clair ? Color.FromRgb(0xC9, 0xDA, 0xEA) : Color.FromRgb(0xBF, 0xD6, 0xEA);
            Color cPlusBord   = _clair ? Color.FromRgb(0x9B, 0xB3, 0xC9) : Color.FromRgb(0x5A, 0x6B, 0x7C);
            Color cPlusTexte  = _clair ? Color.FromRgb(0x62, 0x7D, 0x98) : Color.FromRgb(0x8A, 0x9A, 0xAB);
            Color cLienAmont  = _clair ? Color.FromRgb(0x5B, 0x9B, 0xD5) : Color.FromRgb(0x5A, 0x9F, 0xE6);
            Color cLienAval   = _clair ? Color.FromRgb(0xD9, 0x82, 0x3B) : Color.FromRgb(0xE0, 0x8A, 0x4B);
            Color cEtiquette  = _clair ? Color.FromRgb(0x52, 0x6B, 0x84) : Color.FromRgb(0x8F, 0x9B, 0xAB);

            // ── Les liens d'abord, sous les boîtes ──
            var penAmont = new Pen(Pinceau(cLienAmont), 1.2);
            var penAval  = new Pen(Pinceau(cLienAval), 1.2);
            penAmont.Freeze();
            penAval.Freeze();

            foreach (var l in _liens)
            {
                double x1 = l.De.X + l.De.L / 2;
                double y1 = l.De.Y + l.De.H;
                double x2 = l.Vers.X + l.Vers.L / 2;
                double y2 = l.Vers.Y;
                double dy = y2 - y1;

                var geo = new StreamGeometry();
                using (var ctx = geo.Open())
                {
                    ctx.BeginFigure(new Point(x1, y1), false, false);
                    ctx.BezierTo(new Point(x1, y1 + dy * 0.55),
                                 new Point(x2, y2 - dy * 0.55),
                                 new Point(x2, y2), true, true);
                }
                geo.Freeze();
                dc.DrawGeometry(null, l.Amont ? penAmont : penAval, geo);
            }

            // ── Les boîtes ──
            var famille = new FontFamily("Segoe UI");
            var tfNom = new Typeface(famille, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
            var tfAsn = new Typeface(famille, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

            foreach (var n in _noeuds)
            {
                Brush fond;
                Pen stylo;
                Brush encre1;
                Brush encre2;

                if (n.Plus)
                {
                    fond = Brushes.Transparent;
                    stylo = new Pen(Pinceau(cPlusBord), 1)
                    {
                        DashStyle = new DashStyle(new double[] { 3, 2.5 }, 0)
                    };
                    encre1 = encre2 = Pinceau(cPlusTexte);
                }
                else if (n.Centre)
                {
                    fond = Pinceau(cCentreFond);
                    stylo = new Pen(Pinceau(cCentreBord), 1.2);
                    encre1 = Pinceau(Colors.White);
                    encre2 = Pinceau(cCentreAsn);
                }
                else
                {
                    fond = Pinceau(cFondBoite);
                    stylo = new Pen(Pinceau(cBordBoite), 1);
                    encre1 = Pinceau(cNom);
                    encre2 = Pinceau(cAsn);
                }

                dc.DrawRoundedRectangle(fond, stylo, new Rect(n.X, n.Y, n.L, n.H), 5, 5);

                bool deuxLignes = !string.IsNullOrWhiteSpace(n.Ligne2);

                var t1 = new FormattedText(
                    n.Ligne1,
                    CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    tfNom, 11, encre1, dpi)
                {
                    MaxTextWidth = Math.Max(10, n.L - 10),
                    MaxLineCount = 1,
                    Trimming = TextTrimming.CharacterEllipsis,
                    TextAlignment = TextAlignment.Center
                };
                dc.DrawText(t1, new Point(n.X + 5, n.Y + (deuxLignes ? 6 : 11)));

                if (deuxLignes)
                {
                    var t2 = new FormattedText(
                        n.Ligne2,
                        CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                        tfAsn, 9.5, encre2, dpi)
                    {
                        MaxTextWidth = Math.Max(10, n.L - 10),
                        MaxLineCount = 1,
                        Trimming = TextTrimming.CharacterEllipsis,
                        TextAlignment = TextAlignment.Center
                    };
                    dc.DrawText(t2, new Point(n.X + 5, n.Y + 22));
                }
            }

            // ── Les étiquettes des rangées, à gauche ──
            var tfLabel = new Typeface(famille, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
            var encreLabel = Pinceau(cEtiquette);

            foreach (var e in _etiquettes)
            {
                var tf = new FormattedText(
                    e.Texte,
                    CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    tfLabel, 9, encreLabel, dpi)
                {
                    MaxTextWidth = LabelW - 10
                };
                dc.DrawText(tf, new Point(0, e.Y - tf.Height / 2));
            }
        }

        private static SolidColorBrush Pinceau(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }
    }
}
