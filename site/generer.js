// ============================================================
//  Générateur du site MCEMonitor (GitHub Pages, dossier docs/)
//
//  Sources : site/pages/*.html (fragments de contenu) et site/script.js.
//  Sortie  : docs/index.html, docs/documentation/index.html,
//            docs/telechargements/index.html, docs/captures/index.html,
//            docs/sujets/<clé>/index.html et docs/sitemap.xml.
//
//  Avant : le site était une page unique dont le contenu était chargé en
//  JavaScript (fetch de pages/*.html) et navigué par ancres (#docs, #sujet/x).
//  Les moteurs ne voyaient qu'une page vide. Maintenant chaque rubrique et
//  chaque sujet est une vraie page HTML, avec son titre, sa description et sa
//  canonique.
//
//  Lancer : bun site/generer.js
// ============================================================

import { readFileSync, writeFileSync, mkdirSync } from "fs";
import { join, dirname } from "path";

const RACINE = join(import.meta.dir, "..");
const SOURCE = join(RACINE, "site");
const SORTIE = join(RACINE, "docs");
const BASE = "https://mcemonitor.org";

// Version du CSS : reprise de l'ancien index pour ne pas casser le cache.
const ancienIndex = readFileSync(join(SORTIE, "index.html"), "utf8");
const mCss = ancienIndex.match(/style\.css\?v=(\d+)/);
const VERSION_CSS = mCss ? mCss[1] : "37";

const ORDRE_SUJETS = [
    ["premiers-pas", "Premiers pas"],
    ["email", "Email"],
    ["https", "Accès distant HTTPS"],
    ["on-off", "On/Off"],
    ["mediamonitor", "MediaMonitor"],
    ["rommonitor", "RomMonitor"],
    ["systemmonitor", "SystemMonitor"],
    ["netmonitor", "NetMonitor"],
    ["wakemonitor", "WakeMonitor"],
    ["stopmonitor", "StopMonitor"],
    ["client-windows", "Client Windows"],
    ["client-android", "Client Android"],
    ["a-propos", "Journaux et thème"]
];

// ---------- utilitaires ----------

function esc(s) {
    return String(s)
        .replace(/&/g, "&amp;")
        .replace(/</g, "&lt;")
        .replace(/>/g, "&gt;")
        .replace(/"/g, "&quot;");
}

function lire(chemin) {
    return readFileSync(join(SOURCE, "pages", chemin), "utf8");
}

/** Réécrit les liens et images des fragments pour les vraies URL. */
function reecrire(html) {
    return html
        .replace(/href="#sujet\/([a-z0-9-]+)"/g, 'href="/sujets/$1/"')
        .replace(/href="#downloads"/g, 'href="/telechargements/"')
        .replace(/href="#docs"/g, 'href="/documentation/"')
        .replace(/href="#screenshots"/g, 'href="/captures/"')
        .replace(/href="\.\/netmonitor-schema\.html"/g, 'href="/netmonitor-schema.html"')
        .replace(/src="\.\/assets\//g, 'src="/assets/');
}

/** Sépare le bandeau .hero du reste de la page (il va dans #hero-container). */
function extraireHero(html) {
    const i = html.indexOf('<section class="hero">');
    if (i < 0) return { hero: "", reste: html };
    const j = html.indexOf("</section>", i);
    if (j < 0) return { hero: "", reste: html };
    const hero = html.slice(i, j + "</section>".length);
    const reste = html.slice(0, i) + html.slice(j + "</section>".length);
    return { hero: hero.trim(), reste: reste.trim() };
}

/** Texte brut d'un fragment (pour tirer une description). */
function texteBrut(html) {
    return html.replace(/<[^>]+>/g, " ").replace(/\s+/g, " ").trim();
}

/** Première description trouvée pour un sujet : son premier paragraphe. */
function descriptionSujet(html) {
    const m = html.match(/<p>([\s\S]*?)<\/p>/);
    let texte = m ? texteBrut(m[1]) : "";
    if (texte.length > 155) {
        texte = texte.slice(0, 155);
        const coupe = texte.lastIndexOf(" ");
        if (coupe > 60) texte = texte.slice(0, coupe);
        texte = texte.replace(/[,;:.\s]+$/, "") + "…";
    }
    return texte;
}

function navSujet(cle, classeSupplementaire) {
    const index = ORDRE_SUJETS.findIndex(([c]) => c === cle);
    if (index < 0) return "";
    const precedent = ORDRE_SUJETS[index - 1];
    const suivant = ORDRE_SUJETS[index + 1];

    const lienPrec = precedent
        ? `<a class="sujet-nav-lien" href="/sujets/${precedent[0]}/"><span class="sujet-nav-sens">← Précédent</span><span class="sujet-nav-titre">${esc(precedent[1])}</span></a>`
        : `<span></span>`;
    const lienSuiv = suivant
        ? `<a class="sujet-nav-lien sujet-nav-droite" href="/sujets/${suivant[0]}/"><span class="sujet-nav-sens">Suivant →</span><span class="sujet-nav-titre">${esc(suivant[1])}</span></a>`
        : `<span></span>`;

    const classe = "sujet-nav" + (classeSupplementaire ? " " + classeSupplementaire : "");
    return `<nav class="${classe}">${lienPrec}${lienSuiv}</nav>`;
}

// ---------- gabarit de page ----------

const JSON_LD = `    <script type="application/ld+json">
    {
      "@context": "https://schema.org",
      "@type": "Organization",
      "name": "MCEMonitor",
      "url": "https://mcemonitor.org/",
      "logo": {
        "@type": "ImageObject",
        "url": "https://mcemonitor.org/assets/images/icone-512.png",
        "width": 512,
        "height": 512
      }
    }
    </script>`;

const SCRIPT = readFileSync(join(SOURCE, "script.js"), "utf8");

function assembler({ titre, description, url, hero, contenu, jsonLd }) {
    const abs = BASE + url;
    const t = esc(titre);
    const d = esc(description);

    return `<!DOCTYPE html>
<html lang="fr">
<head>
    <meta charset="UTF-8">
    <meta name="viewport" content="width=device-width, initial-scale=1">
    <title>${t}</title>

    <meta name="description" content="${d}">
    <link rel="canonical" href="${abs}">

    <!-- Aperçu du lien partagé (réseaux, messageries) -->
    <meta property="og:type" content="website">
    <meta property="og:site_name" content="MCEMonitor">
    <meta property="og:locale" content="fr_FR">
    <meta property="og:title" content="${t}">
    <meta property="og:description" content="${d}">
    <meta property="og:url" content="${abs}">
    <meta property="og:image" content="https://mcemonitor.org/assets/images/NetMonitor-UI.png">
    <meta property="og:image:width" content="1500">
    <meta property="og:image:height" content="851">
    <meta name="twitter:card" content="summary_large_image">
    <meta name="twitter:title" content="${t}">
    <meta name="twitter:description" content="${d}">
    <meta name="twitter:image" content="https://mcemonitor.org/assets/images/NetMonitor-UI.png">

    <!-- Icônes : Google n'accepte comme favicon que des carrés multiples de 48 px -->
    <link rel="icon" href="/favicon.svg" type="image/svg+xml">
    <link rel="icon" href="/favicon.ico" sizes="any">
    <link rel="icon" href="/assets/images/icone-32.png" sizes="32x32" type="image/png">
    <link rel="icon" href="/assets/images/icone-48.png" sizes="48x48" type="image/png">
    <link rel="icon" href="/assets/images/icone-96.png" sizes="96x96" type="image/png">
    <link rel="icon" href="/assets/images/icone-144.png" sizes="144x144" type="image/png">
    <link rel="icon" href="/assets/images/icone-192.png" sizes="192x192" type="image/png">
    <link rel="apple-touch-icon" href="/assets/images/icone-180.png">
${jsonLd ? JSON_LD + "\n" : ""}
    <link rel="stylesheet" href="/assets/style.css?v=${VERSION_CSS}">
</head>

<body>
    <!-- Champ de points animé, derrière tout le contenu -->
    <canvas id="fond-particules" aria-hidden="true"></canvas>

    <header class="header">
        <h1>MCEMonitor</h1>
        <nav>
            <a href="/">Accueil</a>
            <a href="/telechargements/">Téléchargements</a>
            <a href="/documentation/">Documentation</a>
            <a href="/captures/">Captures</a>
        </nav>
    </header>

    <!-- HERO FULL WIDTH -->
    <div id="hero-container">${hero ? "\n" + hero + "\n    " : ""}</div>

    <!-- CONTENU -->
    <div id="content">
${contenu}
    </div>

    <!-- VIEWER PREMIUM -->
    <div class="viewer" id="viewer">
        <img id="viewer-img" src="" alt="">
        <button id="viewer-prev" class="viewer-nav">⟨</button>
        <button id="viewer-next" class="viewer-nav">⟩</button>
    </div>

    <footer>
        <p>© 2026 MCEMonitor – Projet open-source</p>
    </footer>

    <script>
${SCRIPT}
    </script>
</body>
</html>
`;
}

function ecrire(chemin, contenu) {
    const complet = join(SORTIE, chemin);
    mkdirSync(dirname(complet), { recursive: true });
    writeFileSync(complet, contenu, "utf8");
    console.log("  " + chemin + "  (" + Buffer.byteLength(contenu) + " o)");
}

// ---------- pages fixes ----------

const DESCRIPTION_ACCUEIL =
    "MCEMonitor – supervision et automatisation de votre Media Center : MediaMonitor, RomMonitor, " +
    "SystemMonitor, NetMonitor, WakeMonitor, StopMonitor. Interface Windows en WPF et client Android.";

console.log("Génération du site :");

{
    const html = reecrire(lire("home.html"));
    const { hero, reste } = extraireHero(html);
    ecrire("index.html", assembler({
        titre: "MCEMonitor – Tableau de bord média",
        description: DESCRIPTION_ACCUEIL,
        url: "/",
        hero,
        contenu: reste,
        jsonLd: true
    }));
}

{
    const html = reecrire(lire("docs.html"));
    const { hero, reste } = extraireHero(html);
    ecrire("documentation/index.html", assembler({
        titre: "Documentation – MCEMonitor",
        description: "Chaque page de l’interface a son sujet : ce qu’elle règle, ce qu’elle permet, " +
                     "et ce qu’il faut savoir avant de la modifier.",
        url: "/documentation/",
        hero,
        contenu: reste
    }));
}

{
    const html = reecrire(lire("downloads.html"));
    const { hero, reste } = extraireHero(html);
    ecrire("telechargements/index.html", assembler({
        titre: "Téléchargements – MCEMonitor",
        description: "Téléchargez la dernière version stable de MCEMonitor ainsi que les versions " +
                     "précédentes publiées sur GitHub.",
        url: "/telechargements/",
        hero,
        contenu: reste
    }));
}

{
    const html = reecrire(lire("screenshots.html"));
    const { hero, reste } = extraireHero(html);
    ecrire("captures/index.html", assembler({
        titre: "Captures – MCEMonitor",
        description: "Les dix pages de MCEMonitor, puis les interfaces de ses modules, en images.",
        url: "/captures/",
        hero,
        contenu: reste
    }));
}

// ---------- sujets ----------

for (const [cle, titre] of ORDRE_SUJETS) {
    const brut = lire("sujets/" + cle + ".html");
    const description = descriptionSujet(brut);
    let html = reecrire(brut);

    // Navigation précédent / suivant, en haut (au-dessus du titre) et en bas.
    const haut = navSujet(cle, "sujet-nav-haut");
    html = html.replace('<section class="sujet">', '<section class="sujet">\n' + haut);
    html = html + "\n" + navSujet(cle);

    ecrire("sujets/" + cle + "/index.html", assembler({
        titre: titre + " – MCEMonitor",
        description,
        url: "/sujets/" + cle + "/",
        hero: "",
        contenu: html
    }));
}

// ---------- sitemap ----------

{
    const lastmod = new Date().toISOString().slice(0, 10);
    const urls = [
        ["/", "1.0"],
        ["/documentation/", "0.8"],
        ["/telechargements/", "0.8"],
        ["/captures/", "0.6"],
        ...ORDRE_SUJETS.map(([cle]) => ["/sujets/" + cle + "/", "0.6"]),
        ["/netmonitor-schema.html", "0.4"]
    ];

    const lignes = urls.map(([u, prio]) =>
        `  <url>\n    <loc>${BASE}${u}</loc>\n    <lastmod>${lastmod}</lastmod>\n    <changefreq>monthly</changefreq>\n    <priority>${prio}</priority>\n  </url>`
    ).join("\n");

    ecrire("sitemap.xml",
`<?xml version="1.0" encoding="UTF-8"?>
<urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">
${lignes}
</urlset>
`);
}

console.log("Terminé : " + (4 + ORDRE_SUJETS.length) + " pages + sitemap.");
