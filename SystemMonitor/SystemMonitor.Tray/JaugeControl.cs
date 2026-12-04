using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace SystemMonitor.Tray
{
    /// <summary>
    /// Cadran circulaire : un arc de 240°, une aiguille, la valeur au centre.
    ///
    /// L'arc prend la couleur de la charge — vert jusqu'à 50 %, ambre jusqu'à 80,
    /// rouge au-delà. La même échelle sert aux pourcentages et aux températures en
    /// degrés ; le débit réseau, lui, est ramené à son maximum par l'appelant.
    /// </summary>
    public sealed class JaugeControl : Control
    {
        private double _valeur;
        private double _maximum = 100;
        private string _unite = "%";
        private bool _indisponible;

        // 240° d'arc, du bas à gauche au bas à droite. En GDI+, les angles
        // croissent dans le sens horaire : 150° part vers le bas-gauche.
        private const float AngleDepart = 150f;
        private const float AngleBalayage = 240f;

        public JaugeControl()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint
                   | ControlStyles.OptimizedDoubleBuffer
                   | ControlStyles.UserPaint
                   | ControlStyles.ResizeRedraw
                   // Sans ce style, affecter un fond transparent leve une exception :
                   // le constructeur de la fenetre echouait avant meme son Show().
                   | ControlStyles.SupportsTransparentBackColor, true);

            Size = new Size(96, 96);
            BackColor = Color.Transparent;
        }

        /// <summary>Libellé sous le cadran : « CPU », « GPU °C », « RAM »…</summary>
        public string Libelle { get; set; } = "";

        /// <summary>Vrai quand la mesure n'existe pas : cadran gris, « — » au centre.</summary>
        public bool Indisponible
        {
            get => _indisponible;
            set { if (_indisponible != value) { _indisponible = value; Invalidate(); } }
        }

        public double Maximum
        {
            get => _maximum;
            set { _maximum = value <= 0 ? 100 : value; Invalidate(); }
        }

        public string Unite
        {
            get => _unite;
            set { _unite = value; Invalidate(); }
        }

        /// <summary>Nombre de décimales affichées : 0 pour cent, 1 pour les Mo/s.</summary>
        public int Decimales { get; set; }

        public double Valeur
        {
            get => _valeur;
            set
            {
                if (Math.Abs(_valeur - value) < 0.05) return;
                _valeur = value;
                Invalidate();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);

            try
            {
                Dessiner(e.Graphics);
            }
            catch (Exception ex)
            {
                // GDI+ renvoie « Out of memory » quand la surface n'est plus peignable :
                // écran éteint, session verrouillée, changement de mode d'affichage.
                // Une image ratée ne doit pas tuer le Tray : on note, et on attend la suivante.
                Journal.Noter("JaugeControl.OnPaint", ex);
            }
        }

        private void Dessiner(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            // Deux lignes de texte sous le cadran : la valeur, puis le libelle.
            const int HauteurTextes = 30;

            int cote = Math.Min(Width, Height - HauteurTextes);
            if (cote < 24) return;

            // Carré du cadran, centré horizontalement, libellé laissé dessous.
            var cercle = new Rectangle((Width - cote) / 2, 2, cote, cote);
            float epaisseur = Math.Max(5f, cote / 14f);
            var zoneArc = Rectangle.Inflate(cercle, -(int)epaisseur, -(int)epaisseur);

            using var fond = new Pen(Color.FromArgb(60, 60, 60), epaisseur)
                { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawArc(fond, zoneArc, AngleDepart, AngleBalayage);

            double rapport = Indisponible ? 0 : Ratio();
            var couleur = Indisponible
                ? Color.FromArgb(90, 90, 90)
                : (CouleurFixe ?? CouleurDe(rapport));

            if (rapport > 0)
            {
                using var arc = new Pen(couleur, epaisseur)
                    { StartCap = LineCap.Round, EndCap = LineCap.Round };
                g.DrawArc(arc, zoneArc, AngleDepart, (float)(AngleBalayage * rapport));
            }

            // Aiguille : du centre vers l'extérieur, à l'angle de la valeur.
            float rayon = zoneArc.Width / 2f;
            var centre = new PointF(zoneArc.Left + rayon, zoneArc.Top + rayon);
            double angle = (AngleDepart + AngleBalayage * rapport) * Math.PI / 180.0;

            var pointe = new PointF(
                centre.X + (float)(Math.Cos(angle) * rayon * 0.72),
                centre.Y + (float)(Math.Sin(angle) * rayon * 0.72));

            using var aiguille = new Pen(couleur, Math.Max(2f, epaisseur / 3f))
                { EndCap = LineCap.Round };
            g.DrawLine(aiguille, centre, pointe);

            using var axe = new SolidBrush(couleur);
            float rAxe = Math.Max(2.5f, epaisseur / 3f);
            g.FillEllipse(axe, centre.X - rAxe, centre.Y - rAxe, rAxe * 2, rAxe * 2);

            // La valeur sous le cadran, et non dedans : l'aiguille la traversait des
            // qu'elle pointait vers le bas.
            string texte = Indisponible
                ? "—"
                : _valeur.ToString("F" + Decimales, System.Globalization.CultureInfo.CurrentCulture) + _unite;

            using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Near };

            using var policeValeur = new Font("Segoe UI", 12f, FontStyle.Bold);
            using var pinceauValeur = new SolidBrush(Indisponible
                ? Color.FromArgb(120, 120, 120)
                : couleur);

            var zoneValeur = new RectangleF(0, cote - 12, Width, 18);
            g.DrawString(texte, policeValeur, pinceauValeur, zoneValeur, format);

            using var policeLibelle = new Font("Segoe UI", 8f);
            using var pinceauLibelle = new SolidBrush(Color.FromArgb(150, 150, 150));

            var zoneLibelle = new RectangleF(0, cote + 6, Width, 14);
            g.DrawString(Libelle, policeLibelle, pinceauLibelle, zoneLibelle, format);
        }

        private double Ratio()
        {
            double r = _valeur / _maximum;
            return r < 0 ? 0 : (r > 1 ? 1 : r);
        }

        /// <summary>
        /// Couleur imposée, qui court-circuite les seuils. Un cadran réseau n'a pas
        /// d'alerte : un débit élevé n'est pas un problème, c'est la ligne qui travaille.
        /// </summary>
        public Color? CouleurFixe { get; set; }

        /// <summary>Vert jusqu'à 50 %, ambre jusqu'à 80, rouge au-delà.</summary>
        private static Color CouleurDe(double rapport)
        {
            if (rapport < 0.5) return Color.FromArgb(0x6C, 0xCB, 0x5F);
            if (rapport < 0.8) return Color.FromArgb(0xFF, 0xB9, 0x00);
            return Color.FromArgb(0xFF, 0x63, 0x47);
        }
    }
}
