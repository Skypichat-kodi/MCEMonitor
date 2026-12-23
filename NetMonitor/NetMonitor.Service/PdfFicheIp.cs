using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PdfSharpCore;
using PdfSharpCore.Drawing;
using PdfSharpCore.Pdf;
using NetMonitor.Service.Models;

namespace NetMonitor.Service
{
    /// <summary>
    /// La fiche d'une adresse IP en PDF : le même contenu que la popup.
    ///
    /// L'arbre du réseau (AS) vient en tête, dessiné comme dans la popup — des
    /// boîtes arrondies reliées par des courbes. Sous le dessin, la liste complète
    /// des amonts et des avals qui n'y tiennent pas : le graphique s'arrête à
    /// quatre boîtes par rangée, le PDF dit qui sont les autres.
    /// </summary>
    public static class PdfFicheIp
    {
        private const double MargeGauche = 28;
        private const double MargeDroite = 28;
        private const double MargeHaut   = 30;
        private const double MargeBas    = 30;
        private const double LargeurUtile = 842 - MargeGauche - MargeDroite;   // A4 paysage : 786
        private const double LargeurLibelle = 190;
        private const int MaxBoites = 4;

        private static readonly XColor Accent      = XColor.FromArgb(0x0F, 0x6C, 0xBD);
        private static readonly XColor GrisTexte   = XColor.FromArgb(0x5F, 0x5F, 0x5F);
        private static readonly XColor Trait       = XColor.FromArgb(0xC0, 0xC0, 0xC0);
        private static readonly XColor TraitPale   = XColor.FromArgb(0xD8, 0xD8, 0xD8);

        // ── Couleurs des boîtes (thème clair, sur papier blanc) ──
        private static readonly XColor BoiteFond   = XColor.FromArgb(0xEA, 0xF3, 0xFB);
        private static readonly XColor BoiteBord   = XColor.FromArgb(0x7F, 0xB3, 0xD8);
        private static readonly XColor BoiteNom    = XColor.FromArgb(0x10, 0x2A, 0x43);
        private static readonly XColor BoiteAsn    = XColor.FromArgb(0x48, 0x65, 0x81);
        private static readonly XColor CentreFond  = XColor.FromArgb(0x1F, 0x2E, 0x45);
        private static readonly XColor CentreAsn   = XColor.FromArgb(0xC9, 0xDA, 0xEA);
        private static readonly XColor PlusBord    = XColor.FromArgb(0x9B, 0xB3, 0xC9);
        private static readonly XColor PlusTexte   = XColor.FromArgb(0x62, 0x7D, 0x98);
        private static readonly XColor LienAmont   = XColor.FromArgb(0x5B, 0x9B, 0xD5);
        private static readonly XColor LienAval    = XColor.FromArgb(0xD9, 0x82, 0x3B);

        private static readonly XFont PoliceTitre     = new("Arial", 18, XFontStyle.Bold);
        private static readonly XFont PoliceSoustitre = new("Arial", 9, XFontStyle.Regular);
        private static readonly XFont PoliceSection   = new("Arial", 11, XFontStyle.Bold);
        private static readonly XFont PoliceLibelle   = new("Arial", 8.5, XFontStyle.Regular);
        private static readonly XFont PoliceValeur    = new("Arial", 8.5, XFontStyle.Regular);
        private static readonly XFont PoliceNomBoite  = new("Arial", 7.8, XFontStyle.Bold);
        private static readonly XFont PoliceAsnBoite  = new("Arial", 6.8, XFontStyle.Regular);
        private static readonly XFont PoliceEtiquette = new("Arial", 6.6, XFontStyle.Bold);
        private static readonly XFont PoliceListeTitre = new("Arial", 9, XFontStyle.Bold);
        private static readonly XFont PoliceListe     = new("Arial", 8, XFontStyle.Regular);
        private static readonly XFont PolicePied      = new("Arial", 7, XFontStyle.Regular);

        // ════════════════════════════════════════════════════════════════
        //  Le document
        // ════════════════════════════════════════════════════════════════

        private sealed class Redacteur
        {
            public PdfDocument Doc = null!;
            public PdfPage Page = null!;
            public XGraphics Gfx = null!;
            public readonly List<XGraphics> Pages = new();
            public double Y;

            public void NouvellePage()
            {
                Page = Doc.AddPage();
                Page.Size = PageSize.A4;
                Page.Orientation = PageOrientation.Landscape;
                Gfx = XGraphics.FromPdfPage(Page);
                Pages.Add(Gfx);
                Y = MargeHaut;
            }

            public void Assurer(double hauteur)
            {
                if (Y + hauteur > Page.Height - MargeBas) NouvellePage();
            }
        }

        public static byte[] Generate(IpDetails d, string machineName)
        {
            using var document = new PdfDocument();
            document.Info.Title = "Fiche IP " + d.Ip;
            document.Info.Author = "MCEMonitor";

            var r = new Redacteur { Doc = document };
            r.NouvellePage();

            // ── En-tête ──
            r.Gfx.DrawString("Fiche d'adresse IP", PoliceSoustitre, Pinceau(GrisTexte),
                             new XPoint(MargeGauche, r.Y + 6));
            r.Gfx.DrawString(d.Ip, PoliceTitre, XBrushes.Black, new XPoint(MargeGauche, r.Y + 28));

            string quand = $"Machine : {machineName} · Généré le {DateTime.Now:dd/MM/yyyy à HH:mm}";
            double largeurQuand = r.Gfx.MeasureString(quand, PoliceSoustitre).Width;
            r.Gfx.DrawString(quand, PoliceSoustitre, Pinceau(GrisTexte),
                             new XPoint(MargeGauche + LargeurUtile - largeurQuand, r.Y + 6));

            r.Y += 40;

            // Réseau (AS) — en premier, comme dans la popup
            DessinerReseauAs(r, d);

            // ── Les sections ──
            Section(r, "Blocage", new (string, string?)[]
            {
                ("État",              d.EstBloquee ? "Bloquée" : "Non bloquée"),
                ("Bloquée le",        Date(d.BloqueeLe)),
                ("Par",               d.BloquePar),
                ("Sévérité",          d.SeveriteBloquee),
                ("Origine",           d.OrigineBloquee),
                ("Raison",            d.RaisonBlocage),
                ("Détails",           d.DetailsBlocage),
                ("Sévérité manuelle", d.SeveriteManuelle),
                ("Forcée le",         Date(d.SeveriteManuelleLe)),
            });

            if (d.Tentatives > 0)
            {
                Section(r, "Tentatives sur l'IP bloquée", new (string, string?)[]
                {
                    ("Nombre",   d.Tentatives.ToString()),
                    ("Première", Date(d.PremiereTentative)),
                    ("Dernière", Date(d.DerniereTentative)),
                });
            }

            Section(r, "Activité", new (string, string?)[]
            {
                ("Alertes dans l'historique", d.NombreAlertes.ToString()),
                ("Encore actives",            d.NombreActives.ToString()),
                ("Alertes ignorées",          d.NombreIgnorees.ToString()),
                ("Première vue",              Date(d.PremiereVue)),
                ("Dernière vue",              Date(d.DerniereVue)),
                ("Dernière sévérité",         d.DerniereSeverite),
                ("Dernier détecteur",         d.DernierDetecteur),
                ("Dernière raison",           d.DerniereRaison),
            });

            string? portsDistants = d.PortsDistants is { Count: > 0 } ? string.Join(", ", d.PortsDistants) : null;
            string? portsLocaux   = d.PortsLocaux   is { Count: > 0 } ? string.Join(", ", d.PortsLocaux)   : null;

            Section(r, "Connexion", new (string, string?)[]
            {
                ("Sens",              d.DerniereVue.HasValue || d.EstBloquee
                                          ? (d.EstSortant
                                                ? (d.EstReponse ? "Sortant — réponse à une connexion entrante" : "Sortant")
                                                : "Entrant")
                                          : null),
                ("Port distant",      d.DernierPortDistant > 0 ? d.DernierPortDistant.ToString() : null),
                ("Port local",        d.DernierPortLocal   > 0 ? d.DernierPortLocal.ToString()   : null),
                ("Ports distants vus", portsDistants),
                ("Ports locaux vus",   portsLocaux),
                ("Processus",         d.Processus is { Count: > 0 } ? string.Join(", ", d.Processus) : null),
                ("Chemin",            d.CheminProcessus),
                ("PID",               d.Pid > 0 ? d.Pid.ToString() : null),
            });

            string pays = d.Pays is { Length: > 0 }
                ? d.CodePays is { Length: > 0 } ? $"{d.Pays} ({d.CodePays})" : d.Pays
                : "";

            Section(r, "Géolocalisation", new (string, string?)[]
            {
                ("Pays",         pays),
                ("Ville",        d.Ville),
                ("FAI",          d.Fai),
                ("Organisation", d.Organisation),
                ("Nom inverse",  d.NomInverse),
                ("Résolu le",    Date(d.ResoluLe)),
            });

            var listes = new List<(string, string?)>();

            if (d.Listes != null)
                foreach (var l in d.Listes)
                    listes.Add((l.Nom, !string.IsNullOrWhiteSpace(l.Libelle)
                        ? l.Libelle
                        : (l.Presente ? "oui" : "non")));

            listes.Add(("Scanner connu", d.EstScannerConnu ? "oui" : "non"));
            listes.Add(("Marquée Safe manuellement", d.SafeManuel ? "oui" : "non"));

            Section(r, "Listes et confiance", listes.ToArray());

            DessinerPieds(document, r.Pages, d.Ip);

            foreach (var g in r.Pages) g.Dispose();

            using var ms = new MemoryStream();
            document.Save(ms, false);
            return ms.ToArray();
        }

        // ════════════════════════════════════════════════════════════════
        //  Le réseau (AS)
        // ════════════════════════════════════════════════════════════════

        private sealed class Boite
        {
            public double X, Y, L, H;
            public string Ligne1 = "";
            public string Ligne2 = "";
            public bool Plus;
            public bool Centre;
            public int Asn;
        }

        private static void DessinerReseauAs(Redacteur r, IpDetails d)
        {
            r.Assurer(24);
            r.Gfx.DrawString("RÉSEAU (AS)", PoliceSection, Pinceau(Accent), new XPoint(MargeGauche, r.Y + 10));
            r.Y += 18;

            var a = d.As;

            if (a == null)
            {
                r.Gfx.DrawString("AS non résolu (pas de réponse de RIPE Stat).", PoliceValeur,
                                 Pinceau(GrisTexte), new XPoint(MargeGauche, r.Y + 9));
                r.Y += 20;
                return;
            }

            // Légende : le préfixe de l'adresse et les compteurs du réseau.
            string legende = (string.IsNullOrWhiteSpace(a.Prefixe) ? "" : "Préfixe " + a.Prefixe + " · ")
                           + $"{a.NombreAmonts} amonts · {a.NombreAvals} avals · {a.NombrePairs} pairs";
            r.Gfx.DrawString(legende, PoliceSoustitre, Pinceau(GrisTexte), new XPoint(MargeGauche, r.Y + 9));
            r.Y += 18;

            // ── Le dessin (même géométrie que ArbreAs / le SVG web) ──
            var amonts = (a.Amonts ?? new List<AsVoisin>()).Take(MaxBoites).ToList();
            var avals  = (a.Avals  ?? new List<AsVoisin>()).Take(MaxBoites).ToList();

            var sous = new List<AsVoisin>();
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

            var c0 = new List<Boite>();
            foreach (var s in sous.Take(MaxBoites)) c0.Add(CreerBoite(s));
            if (sous.Count > MaxBoites) c0.Add(CreerPlus(sous.Count - MaxBoites));

            var c1 = new List<Boite>();
            foreach (var am in amonts) c1.Add(CreerBoite(am));
            if (a.NombreAmonts > amonts.Count) c1.Add(CreerPlus(a.NombreAmonts - amonts.Count));

            var centre = new Boite
            {
                Ligne1 = string.IsNullOrWhiteSpace(a.Nom) ? "AS" + a.Asn : a.Nom,
                Ligne2 = "AS" + a.Asn,
                Centre = true,
                Asn = a.Asn
            };
            var c2 = new List<Boite> { centre };

            var c3 = new List<Boite>();
            foreach (var av in avals) c3.Add(CreerBoite(av));
            if (a.NombreAvals > avals.Count) c3.Add(CreerPlus(a.NombreAvals - avals.Count));

            var rangees = new List<(string Label, List<Boite> Boites)>();
            if (c0.Count > 0) rangees.Add(("AMONTS DES AMONTS", c0));
            if (c1.Count > 0) rangees.Add(("AMONTS", c1));
            rangees.Add(("CE RÉSEAU", c2));
            if (c3.Count > 0) rangees.Add(("AVALS", c3));

            const double LabelW = 96, Gap = 8, BoxH = 38, GapCouche = 36;
            int nMax = rangees.Max(ra => ra.Boites.Count);
            double dispo = LargeurUtile - LabelW;
            double boxW = Math.Min(160, (dispo - (nMax - 1) * Gap) / nMax);

            double y0 = r.Y;
            double y = y0;

            foreach (var (label, boites) in rangees)
            {
                int n = boites.Count;
                double total = n * boxW + (n - 1) * Gap;
                double x0 = MargeGauche + LabelW + (dispo - total) / 2;

                for (int i = 0; i < n; i++)
                {
                    boites[i].X = x0 + i * (boxW + Gap);
                    boites[i].Y = y;
                    boites[i].L = boxW;
                    boites[i].H = BoxH;
                }

                y += BoxH + GapCouche;
            }

            double hauteur = y - GapCouche - y0;

            // Une rangée entière doit tenir sur une page : pas de graphe coupé en deux.
            if (y0 + hauteur > r.Page.Height - MargeBas)
            {
                r.NouvellePage();
                double delta = r.Y - y0;
                y0 = r.Y;
                foreach (var (_, boites) in rangees)
                    foreach (var b in boites) b.Y += delta;
            }

            // Les étiquettes des rangées, à gauche, centrées sur leur rangée.
            foreach (var (label, boites) in rangees)
            {
                double yc = boites[0].Y + BoxH / 2;
                bool deux = label == "AMONTS DES AMONTS";
                string l1 = deux ? "AMONTS DES" : label;
                r.Gfx.DrawString(l1, PoliceEtiquette, Pinceau(GrisTexte),
                                 new XPoint(MargeGauche, yc + (deux ? -1 : 3)));
                if (deux)
                    r.Gfx.DrawString("AMONTS", PoliceEtiquette, Pinceau(GrisTexte),
                                     new XPoint(MargeGauche, yc + 8));
            }

            // Les liens
            var penAmont = new XPen(LienAmont, 1.0);
            var penAval  = new XPen(LienAval, 1.0);

            foreach (var (asnSous, asnParent) in aretes)
            {
                var de = c0.FirstOrDefault(b => !b.Plus && b.Asn == asnSous);
                var vers = c1.FirstOrDefault(b => !b.Plus && b.Asn == asnParent);
                if (de != null && vers != null)
                    TracerLien(r.Gfx, penAmont, de, vers);
            }

            foreach (var am in c1)
                if (!am.Plus) TracerLien(r.Gfx, penAmont, am, centre);

            foreach (var av in c3)
                if (!av.Plus) TracerLien(r.Gfx, penAval, centre, av);

            // Les boîtes
            foreach (var (_, boites) in rangees)
                foreach (var b in boites)
                    DessinerBoite(r.Gfx, b);

            r.Y = y0 + hauteur + 14;

            // ── Les listes de ce qui n'est pas dans le dessin ──
            var autresAmonts = (a.Amonts ?? new List<AsVoisin>()).Skip(MaxBoites).ToList();
            var autresAvals  = (a.Avals  ?? new List<AsVoisin>()).Skip(MaxBoites).ToList();

            ListeVoisins(r, "Autres amonts", autresAmonts);
            ListeVoisins(r, "Autres avals", autresAvals);
        }

        private static Boite CreerBoite(AsVoisin v)
        {
            bool sansNom = string.IsNullOrWhiteSpace(v.Nom);
            return new Boite
            {
                Ligne1 = sansNom ? "AS" + v.Asn : v.Nom,
                Ligne2 = sansNom ? "" : "AS" + v.Asn,
                Asn = v.Asn
            };
        }

        private static Boite CreerPlus(int n)
            => new() { Ligne1 = "+" + n, Ligne2 = "autres", Plus = true, Asn = -1 };

        private static void TracerLien(XGraphics gfx, XPen pen, Boite de, Boite vers)
        {
            double x1 = de.X + de.L / 2, y1 = de.Y + de.H;
            double x2 = vers.X + vers.L / 2, y2 = vers.Y;
            double dy = y2 - y1;
            gfx.DrawBezier(pen,
                new XPoint(x1, y1),
                new XPoint(x1, y1 + dy * 0.55),
                new XPoint(x2, y2 - dy * 0.55),
                new XPoint(x2, y2));
        }

        private static void DessinerBoite(XGraphics gfx, Boite b)
        {
            XBrush fond;
            XPen stylo;
            XColor c1, c2;

            if (b.Plus)
            {
                fond = new XSolidBrush(XColors.Transparent);
                stylo = new XPen(PlusBord, 0.8) { DashStyle = XDashStyle.Dash };
                c1 = c2 = PlusTexte;
            }
            else if (b.Centre)
            {
                fond = new XSolidBrush(CentreFond);
                stylo = new XPen(CentreFond, 1);
                c1 = XColors.White;
                c2 = CentreAsn;
            }
            else
            {
                fond = new XSolidBrush(BoiteFond);
                stylo = new XPen(BoiteBord, 0.9);
                c1 = BoiteNom;
                c2 = BoiteAsn;
            }

            gfx.DrawRoundedRectangle(stylo, fond, b.X, b.Y, b.L, b.H, 5, 5);

            bool deux = !string.IsNullOrWhiteSpace(b.Ligne2);

            TexteCentre(gfx, Tronquer(gfx, b.Ligne1, PoliceNomBoite, b.L - 8), PoliceNomBoite,
                        new XSolidBrush(c1), b.X, b.L, b.Y + (deux ? 16 : 22));

            if (deux)
                TexteCentre(gfx, Tronquer(gfx, b.Ligne2, PoliceAsnBoite, b.L - 8), PoliceAsnBoite,
                            new XSolidBrush(c2), b.X, b.L, b.Y + 30);
        }

        private static void TexteCentre(XGraphics gfx, string texte, XFont police, XBrush encre,
                                        double x, double largeur, double yBaseline)
        {
            double w = gfx.MeasureString(texte, police).Width;
            gfx.DrawString(texte, police, encre, new XPoint(x + (largeur - w) / 2, yBaseline));
        }

        /// <summary>
        /// Les réseaux absents du dessin — au-delà de la quatrième boîte —, nommés
        /// un par un sous le graphique, sur deux colonnes pour ne pas allonger la page.
        /// </summary>
        private static void ListeVoisins(Redacteur r, string titre, List<AsVoisin> liste)
        {
            if (liste.Count == 0) return;

            r.Assurer(24);
            r.Gfx.DrawString($"{titre} ({liste.Count})", PoliceListeTitre, XBrushes.Black,
                             new XPoint(MargeGauche, r.Y + 9));
            r.Y += 13;

            r.Gfx.DrawLine(new XPen(TraitPale, 0.5), MargeGauche, r.Y, MargeGauche + LargeurUtile, r.Y);
            r.Y += 4;

            const double ecart = 16;
            double largeurColonne = (LargeurUtile - ecart) / 2;
            int parColonne = (liste.Count + 1) / 2;

            for (int i = 0; i < parColonne; i++)
            {
                r.Assurer(12);

                for (int c = 0; c < 2; c++)
                {
                    int idx = c == 0 ? i : i + parColonne;
                    if (idx >= liste.Count) continue;

                    var v = liste[idx];
                    string ligne = "AS" + v.Asn + (string.IsNullOrWhiteSpace(v.Nom) ? "" : " — " + v.Nom);
                    double x = MargeGauche + c * (largeurColonne + ecart);

                    r.Gfx.DrawString(Tronquer(r.Gfx, ligne, PoliceListe, largeurColonne), PoliceListe,
                                     XBrushes.Black, new XPoint(x, r.Y + 8));
                }

                r.Y += 11;
            }

            r.Y += 8;
        }

        // ════════════════════════════════════════════════════════════════
        //  Les sections libellé / valeur
        // ════════════════════════════════════════════════════════════════

        private static void Section(Redacteur r, string titre, (string Libelle, string? Valeur)[] lignes)
        {
            var retenues = lignes.Where(l => !string.IsNullOrWhiteSpace(l.Valeur)).ToList();
            if (retenues.Count == 0) return;

            r.Assurer(30);
            r.Gfx.DrawString(titre.ToUpperInvariant(), PoliceSection, Pinceau(Accent),
                             new XPoint(MargeGauche, r.Y + 10));
            r.Y += 14;
            r.Gfx.DrawLine(new XPen(TraitPale, 0.5), MargeGauche, r.Y, MargeGauche + LargeurUtile, r.Y);
            r.Y += 5;

            double largeurValeur = LargeurUtile - LargeurLibelle;

            foreach (var (libelle, valeur) in retenues)
            {
                r.Assurer(13);
                r.Gfx.DrawString(libelle, PoliceLibelle, Pinceau(GrisTexte),
                                 new XPoint(MargeGauche, r.Y + 9));
                r.Gfx.DrawString(Tronquer(r.Gfx, valeur!, PoliceValeur, largeurValeur), PoliceValeur,
                                 XBrushes.Black, new XPoint(MargeGauche + LargeurLibelle, r.Y + 9));
                r.Y += 13;
            }

            r.Y += 8;
        }

        // ════════════════════════════════════════════════════════════════
        //  Outils
        // ════════════════════════════════════════════════════════════════

        private static string Tronquer(XGraphics gfx, string texte, XFont police, double largeur)
        {
            if (string.IsNullOrEmpty(texte)) return "";

            if (gfx.MeasureString(texte, police).Width <= largeur) return texte;

            int longueur = texte.Length;

            while (longueur > 1 && gfx.MeasureString(texte.Substring(0, longueur) + "…", police).Width > largeur)
                longueur--;

            return texte.Substring(0, longueur) + "…";
        }

        private static XSolidBrush Pinceau(XColor c) => new(c);

        private static string Date(DateTime? quand)
            => quand.HasValue ? quand.Value.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss") : "";

        private static void DessinerPieds(PdfDocument document, List<XGraphics> pages, string ip)
        {
            int total = document.PageCount;

            for (int i = 0; i < total && i < pages.Count; i++)
            {
                var page = document.Pages[i];
                var gfx = pages[i];

                double y = page.Height - 18;

                gfx.DrawLine(new XPen(Trait), MargeGauche, y - 10, page.Width - MargeGauche, y - 10);

                gfx.DrawString($"NetMonitor — fiche {ip}", PolicePied, XBrushes.Gray,
                               new XPoint(MargeGauche, y));

                string pagination = $"Page {i + 1} / {total}";
                double largeur = gfx.MeasureString(pagination, PolicePied).Width;
                gfx.DrawString(pagination, PolicePied, XBrushes.Gray,
                               new XPoint(page.Width - MargeGauche - largeur, y));
            }
        }
    }
}
