# TODO MCEMonitor

TODO global du projet, organisé par thème.

---

## 🧭 Règle de méthode

### Parité des migrations d'interface

Une migration (WinForms → WPF, refonte d'un onglet, remplacement d'un contrôle) ne peut pas être
déclarée terminée sans un **tableau de parité** établi par recherche dans le code — jamais de mémoire.

À vérifier pour chaque fonction de l'ancienne interface :

- appels IPC aux services (`...IpcClient.XxxAsync`) ;
- opérations sur les tâches planifiées (`TaskSchedulerHelper.*`) ;
- fichiers de configuration lus et écrits ;
- services démarrés, arrêtés, rechargés à chaud ;
- envois de mail, exports, confirmations.

Relevé de l'ancienne interface :

```bash
grep -o "[A-Za-z]*IpcClient\.[A-Za-z]*" MCEMonitor.old/MainForm.cs | sort -u
grep -o "TaskSchedulerHelper\.[A-Za-z]*" MCEMonitor.old/MainForm.cs | sort -u
```

Puis vérifier chaque résultat dans la nouvelle interface. Audit du 2026-11-22 : 23 opérations sur
tâches retrouvées, 2 appels IPC et 1 lecture du mode de la tâche perdus — corrigés.

Deuxième audit, même jour, après deux régressions signalées en usage :

```bash
grep -o '"[A-Za-z0-9._]*\.exe"' MCEMonitor.old/MainForm.cs | sort -u
grep -oE "private +(async +)?void +[A-Za-z0-9_]+" MCEMonitor.old/MainForm.cs | sort -u
```

À vérifier également, en plus des appels IPC et des tâches :

- **les `Process.Start`** — lancement des Tray, des interfaces de modules, des dossiers, des pages web ;
- **les tâches `ONLOGON`** des Tray, distinctes des tâches de service (`ONSTART`) ;
- **les gestionnaires d'événements** (boutons, cases, minuteries), un par un, avec leur action attendue.

Constat du 2026-11-22 : les boutons « Ouvrir … » ne lançaient plus les Tray et les boutons
« Automatique » ne recréaient plus leurs tâches `ONLOGON`. Ces deux points ne ressortaient pas de la
première requête, qui ne cherchait que les classes `*IpcClient` et `TaskSchedulerHelper`.

### Chaînes traduisibles

Toute chaîne visible ajoutée ou modifiée dans une interface — `{loc:Tr '…'}` dans le XAML,
`LanguageManager.Get("…")` dans le C# — doit exister dans **`fr-FR.json` et `en-GB.json`**.

Le `LanguageManager` retombe silencieusement sur la clé : un oubli ne casse rien et n'écrit aucune
erreur, il affiche simplement du français à un utilisateur anglophone. Le défaut est donc invisible
sans contrôle explicite.

Contrôle à faire sur chaque fichier d'interface modifié :

```bash
for f in MCEMonitor.UI/*.xaml; do
  grep -ho "loc:Tr '[^']*'" "$f" | sed "s/loc:Tr '//; s/'$//" | sort -u
done | while IFS= read -r c; do
  grep -qF "\"$c\"" MCEMonitor.Languages/Languages/fr-FR.json || echo "fr-FR manque : $c"
  grep -qF "\"$c\"" MCEMonitor.Languages/Languages/en-GB.json || echo "en-GB manque : $c"
done
```

Le contrôle est muet quand tout est traduit. Il signale normalement six lignes, qui ne sont **pas** des
oublis : `MediaMonitor`, `NetMonitor`, `RomMonitor`, `StopMonitor`, `SystemMonitor` et `WakeMonitor`
sont des noms propres de modules, affichés tels quels dans les deux langues et volontairement absents
des fichiers de traduction. Tout autre nom signalé est un vrai oubli.

Les clés sont des phrases françaises : les insérer dans les deux fichiers dans l'ordre alphabétique du
bloc des phrases (pas celui des clés techniques `App.Title`, `Net.BlockIp`…), en conservant le BOM et
les fins de ligne CRLF.

Rappel de déploiement : l'application lit les traductions depuis
`C:\ProgramData\MCEMonitor\Languages`, alimenté par `build.bat` et l'installeur. Une clé ajoutée n'a
donc aucun effet tant que l'application n'a pas été recompilée puis réinstallée.

Constat du 2026-11-22 : 15 clés absentes (surcharge disque de RomMonitor, libellés de `ServiceReload`),
invisibles en français à cause du repli. Ajoutées en `fr-FR` et `en-GB` (commit `8208797`).

---

## 🔧 En cours

_(rien)_

## 📋 À faire

### 🔴 Échéance datée

_(rien)_

### 🟡 Planifié

- [ ] **Traduire `de-DE` et `es-ES`** *(via Autotrad)*
  - Les deux fichiers sont vides (`{}`) ; `fr-FR` (1 192 clés) et `en-GB` (1 193 clés) sont complets
  - Autotrad remplit les JSON depuis les clés détectées dans le code (XAML, C#, HTML)
  - **Priorité** : 🟡 moyenne (dépend d'une passe Autotrad + clé API)

### 🟢 Opportuniste

- [ ] **Pages de login des modules : `<meta name="robots" content="noindex, nofollow">`**
  - Bing a mis du temps à retirer les sous-domaines de service (`netmonitor.mcemonitor.org` …) de son
    index malgré l'en-tête Caddy `X-Robots-Tag: noindex, nofollow, noarchive` et le `robots.txt`
    (`Disallow: /`) ; retrait demandé via Bing Webmaster Tools
  - **Ceinture et bretelles** : ajouter `<meta name="robots" content="noindex, nofollow">` dans le
    HTML des pages de login des quatre modules (NetMonitor `Web/LoginPages.cs`, MediaMonitor,
    RomMonitor, SystemMonitor) — couvre aussi les pages servies sans passer par Caddy
  - **Priorité** : 🟢 basse

- [ ] **Renforcer les ACL de `email.config` et des `*.web.config`**
  - Ces fichiers contiennent les mots de passe SMTP et web. Leur ACL actuelle accorde **`BUILTIN\Utilisateurs : Read`**, donc tout compte local peut les lire
  - `icacls` de l'installeur retire l'héritage mais accorde délibérément la lecture au groupe Utilisateurs : la protection porte sur la *modification*, pas la confidentialité
  - **Piste** : ne garder que `SYSTEM` et `Administrateurs`. Les services tournent en SYSTEM et l'UI en `requireAdministrator`, aucun Tray ne lit ces fichiers (vérifié)
  - **Écarté pour l'instant** : Christophe ne veut pas y toucher. DPAPI couvre déjà le vol de fichier, pas la lecture locale
  - **Priorité** : 🟡 moyenne

---

## ✅ Terminé récent

### Session 2026-12-24 — la protection des ports mise à l'épreuve, et l'audit qui se laisse trouver

**Protection des ports — test de bout en bout** (8089 Aspia, 8050 Aspia, 15901 VNC) :

- bloqué depuis Internet (timeout 6 s sur ipcow), toujours ouvert en LAN et en hairpin ;
- ligne supprimée → port rouvert (vérifié en VNC, bannière `RFB 003.008`), ligne remise → rebloqué ;
- lignes d'audit « Connexion autorisée sur le port … (autorisé : réseau local / skypichat.mooo.com) »
  visibles ; une IP blacklistée (151.243.11.105) apparue à tort dans l'audit : trace de l'ancienne
  version, purgée.

**Correctifs issus du log** :

- **WinDivert voit les SYN avant que le pare-feu ne les jette** : les lignes « Connexion autorisée »
  sans « (autorisé : …) » étaient des tentatives bloquées → `TracerConnexionPortProtege` sort si
  l'hôte est vide ; purge au démarrage des fausses traces PortGuard de l'ancienne version
  (`LoadAudit`, message sans « (autorisé : ») ;
- **`[WARN] netsh … set rule … exit=1`** à chaque nouveau port : `add` direct si le port n'est pas
  encore dans `_appliques`, `set` seulement pour la mise à jour sur place ;
- **inondation `IPC ERREUR : Access to the path is denied`** : le pipe IPC était à 1 instance, un client
  qui n'avait pas relâché son tuyau faisait échouer la création en boucle → `ServiceIpcServer`
  : 4 instances, pause 100 ms avant de réessayer, message limité à une fois par minute.

**Audit — UI et web** :

- UI : le filtre (Détecteur + Recherche) et le tri par colonne portaient seulement sur les 12 lignes
  affichées (triées par nombre → les groupes PortGuard à 1 occurrence restaient cachés) →
  `AppliquerFiltreAudit()` filtre et trie sur `_allAuditGrouped` avant la limite ; la combo Détecteur
  est remplie depuis la liste complète (PortGuard y figure) ; `HandleGridSorting` rappelle
  `AppliquerFiltreAudit()` pour AuditGrid ;
- web : plus de `Take(200)` sur l'audit ; `data-sort="yyyyMMddHHmmss"` sur toutes les cellules de
  dates des tableaux (le tri JS comparait `dd/MM HH:mm:ss` comme du texte).

**UI Réglages** :

- bouton supprimer par ligne épuré : glyphe Segoe MDL2 `E74D` sans fond ni contour, rouge au survol,
  colonne 32 px ;
- style `CellulesReglages` (marge 8 px à gauche / 6 px à droite) sur les 8 grilles des Réglages et des
  Appareils de confiance.

**Désinstallation — libération du pare-feu (testé sur MCE11-SALON : désinstaller → réinstaller) :**

- commande IPC **`firewall-release`** → `NetMonitorEngine.LibererPareFou()` : verrou `_pareFouLibere`
  (plus aucune resynchronisation), arrêt de `PortGuardService`, `FirewallHelper.ReleaseAllRules()`
  (`NetMonitor-Block-*` IP et processus, `NetMonitor-PortGuard-*`, `NetMonitorWebPort`) —**sans toucher
  aux fichiers d'état** : `blocked_ips.json`, `NetMonitor.config`, historiques restent ;
- désinstalleur (`MCEMonitorInstaller.iss`) : `LibererPareFeuNetMonitor()` appelée à l'étape
  `usUninstall` (avant le `taskkill` de `[UninstallRun]`) — script PowerShell temporaire qui envoie la
  commande au pipe `MCEMonitor_NetMonitorPipe`, puis filet `Remove-NetFirewallRule -DisplayName
  'NetMonitor-*'` et `'NetMonitorWebPort'` (service arrêté / silencieux) ;
- vérifié : après désinstallation plus aucune règle `NetMonitor*`, les 5 IP de `blocked_ips.json`
  conservées ; après réinstallation les 5 IP reviennent bloquées et la règle `NetMonitorWebPort`
  (TCP 14003) est recréée au démarrage (ajout dans `Program.cs` — elle n'était créée que par
  `RestartWebServer()`, donc absente tant qu'on n'avait pas cliqué « Appliquer » sur le serveur Web).

**Site web — refonte en pages statiques (pour les moteurs de recherche)** :

- le site était une page unique dont le contenu était chargé en JavaScript (`fetch` de
  `pages/*.html`) et navigué par ancres (`#docs`, `#sujet/x`) — Google n'y voyait qu'une page vide ;
- sources déplacées dans `site/` (`site/pages/*.html`, `site/script.js`) et générateur
  **`site/generer.js`** (`bun site/generer.js`) qui écrit dans `docs/` : `index.html`,
  `documentation/index.html`, `telechargements/index.html`, `captures/index.html`,
  `sujets/<clé>/index.html` (13 sujets) — chacune avec son titre, sa description, sa canonique,
  les balises OpenGraph/Twitter et les favicons en chemins absolus ;
- liens réécrits (`#sujet/x` → `/sujets/x/`, `#docs` → `/documentation/`, `#downloads` →
  `/telechargements/`, `#screenshots` → `/captures/`, images `./assets/` → `/assets/`),
  navigation précédent/suivant des sujets générée en HTML (plus par JS) ; le script (viewer,
  particules) est inliné dans chaque page ; `docs/pages/` a disparu de la publication ;
- `sitemap.xml` : 18 URL (à la place de 2) ; `netmonitor-schema.html` : lien retour, image,
  description et canonique remis d'équerre ;
- pause après : demander l'indexation dans Search Console (et laisser Google recrawler le favicon).

**Release 3.7.6** publiée (`v3.7.6`, Latest) : `MCEMonitorSetup-3.7.6.0.exe` + `MCEMonitorClient-3.7.6.apk`
(versionName 3.7.6, versionCode 30706).

**Commits** : `e2996b0` (traces PortGuard, add direct, boucle IPC, UI), `0e79055` (audit UI + web,
purge), `15c41b9` (désinstallation / pare-feu), `cf3dc37` (TODO).

### Session 2026-12-23 — l'IP publique au peigne fin, et la protection des ports

**Audit des ports ouverts sur la box** (IP publique `90.48.71.48`, MCE-SERVER `192.168.1.19`) :

- **80 et 443** : Caddy (normal) ; **3306** : MariaDB 10.4.17 exposée (vue par Shodan) — fermée par
  Christophe dans la Livebox ; **8050 et 8089** : routeur Aspia ; **15901** : VNC (RFB 003.008,
  VNC Auth + TightVNC) ; 8080 ne répond pas ; rien d'autre sur ~300 ports testés ;
- **IPv6** : l'adresse globale de MCE-SERVER répond en direct depuis le LAN (80, 135, 443, 445,
  3306, 11001-14001) mais **timeout depuis Internet** → le pare-feu de la Livebox filtre tout l'IPv6 entrant.

**NetMonitor — la fiche d'IP dit le niveau IPsum** (WPF + web + PDF) :

- la ligne IPsum de « Listes et confiance » ne dit plus « oui » mais **Critique** (≥ 7, rouge),
  **Warning** (5-6, orange), **Listé (n)** (1-4, vert), **Sain** (0, vert), **Inconnu** (liste non
  chargée, gris) ; `AppartenanceListe.Libelle`/`Ton`, `ThreatIntelService.IpsumCharge`, couleur par
  ligne dans `FenetreDetailsIp` (survol `AjouterSection`), classes `.fiche-critical/warning/ok/unknown`.

**NetMonitor — pastilles d'état WinDivert et GeoIP sur la page web** : dans `.info-grid` de
`NetPage.html` (mêmes couleurs que la barre d'état WPF : vert actif, orange conflit, rouge quota
GeoIP, gris désactivé) avec infobulles traduites ; `BuildEtatWinDivertDot` / `BuildEtatGeoIpDot`.

**NetMonitor — Protection des ports (nouveau)** :

- carte **« 🔒 Protection des ports »** dans Réglages : grille **Port | Nom de domaine ou IP**
  (lignes ajoutées/supprimées librement), bouton **Appliquer** → écrit `PortGuardRules` dans
  `NetMonitor.config` puis `ReloadConfigAsync()` ; le bouton général « Enregistrer les réglages »
  inclut aussi la table ; une ligne invalide bloque l'enregistrement avec un message ;
- `Services/PortGuardService.cs` : une règle pare-feu **`NetMonitor-PortGuard-<port>`** par port
  (TCP entrant, `remoteip` = complément IPv4 des plages LAN + des IP/domaines autorisés), domaines
  résolus **toutes les 60 s**, mise à jour **sur place** (`set rule ... new remoteip`), **grâce de
  15 min** sur échec DNS (dernière IP conservée), suppression de la règle quand une ligne disparaît
  → port rouvert ; colonne hôte : domaine, IP ou CIDR ; IPv4 seulement (IPv6 filtré par la Livebox) ;
- `FirewallHelper` : `Add/Set/Delete/DeleteAllPortGuardRules` ; `get-config` expose `portGuardRules` ;
  7 traductions fr-FR / en-GB ; commentaire d'en-tête de la clé dans `MergeConfigFile` ;
- **trace d'audit** : un SYN entrant sur un port protégé (connexion laissée passer par le pare-feu)
  → ligne « **Connexion autorisée sur le port N** (autorisé : hôte) », Détecteur `PortGuard`,
  Severity Safe, IP/ports/PID/processus + géo/IPsum/pastilles ; SYN retransmis dédoublonnés 2 s ;
  `PortGuardService.HoteAutorise(port, ip)` sans DNS (dernière résolution en cache).

**Commit** : `945bc73` (niveau IPsum + pastilles web), puis commit protection des ports.

### Session 2026-12-22 — pastilles de voies dans NetMonitor, et l'OTP arrive dans MediaMonitor

**NetMonitor — pastilles IPsum / WinDivert / ETW dans les tableaux** (UI WPF + web) :

- trois colonnes ajoutées juste avant `(i)` / `(+)` dans les 5 tableaux — Intrusions actives, IP bloquées,
  Tentatives, Historique, Alertes ignorées — avec les tons des logos de la fiche : IPsum selon le niveau
  (rouge ≥ 7, orange 5-6, vert sinon), voie selon la sévérité (Critical/High rouge, Warning/Info/ToCheck
  orange, sinon vert) ; rond vide au contour du thème quand la voie n'a jamais vu l'IP ;
- **les deux voies par IP** : `VoiesDe(ip)` cumule ETW et WinDivert sur tout l'historique ; la fiche
  (WPF + web) affiche les deux logos ; `BlockedIpInfo.Voie` persistée au blocage (+ déduction depuis le
  message pour les anciens) car `_alerts` est plafonné à 500 entrées ;
- « Ce réseau » de l'arbre AS élargie à la largeur de son nom (WPF + web).

**NetMonitor — autres** : « Réanalyser les blocages » relance la géoloc des IP bloquées sans géoloc
(après un quota GeoIP épuisé) sans retaper les IP déjà localisées ; session expirée → les `fetch` JSON
redirigent vers `/login` au lieu d'une erreur JSON (6 pages MediaMonitor + NetMonitor) ; UI : colonnes
IPsum/WinDivert/ETW à 86 px, même ScrollViewer externe que l'Audit sur les 4 grilles (largeurs étoile
passées en fixe), colonnes FAI/Organisation/Détails + 1/3 — et côté web : mêmes élargissements, tableau
Historique défilable (`table-layout: auto`).

**MediaMonitor — OTP (portage de NetMonitor, aucune dépendance)** :

- `LoginService` (code 6 chiffres par e-mail via le SMTP existant, 5 min, 3 essais max),
  `LoginPages` (étape code + « Se souvenir 30 jours »), `SessionStore` (appareils de confiance
  persistés dans `MediaMonitor\trusted_devices.json`, empreinte HMAC), `WebServer` (IP locale directe,
  `X-Forwarded-For` derrière Caddy, cookie de confiance) ; `OtpEnabled` / `OtpSessionMinutes` /
  `OtpCodeLength` dans `MediaMonitor.web.config` ;
- IPC `set-otp-enabled`, `get-trusted-devices`, `revoke-trusted-device(s)` + `ReloadWebServerSettings` ;
- UI MediaMonitor : **nouvel onglet « Réglages »** (Serveur Web déplacé, **Appareils de confiance** avec
  interrupteur OTP et tableau des appareils, **Serveur TV** sans Expander — plus de flèche) ; Surveillance
  ne garde que Log/Email + tableaux ; colonne Action 130 px, texte centré verticalement ;
- 12 traductions OTP ajoutées en `fr-FR` et `en-GB`.

### Session 2026-12-20 — la lecture d'un média depuis la fiche web (HLS)

**But** : lancer la lecture d'un média depuis la popup d'infos de MediaMonitor, dans le navigateur
— les `.ts` (MPEG-TS) n'étant pas lisibles tels quels, il faut les convertir en flux que le
navigateur sait lire, sans attendre la fin de la conversion.

**Chaîne serveur** (`StreamHandler.cs` + `WebServer.cs`) :

- routes `GET /play` (page lecteur), `GET /prepare` (état JSON, lance la conversion au besoin),
  `GET /hls/<clé>/<fichier>` (playlist + segments), `GET /stop`, `GET /stream` (fichiers directs,
  Range 206) ;
- cache sous `StreamCache\<hash>` (SHA256 de chemin|taille|date) : dossier HLS — playlist `event`
  + segments de 4 s (`-f hls -hls_time 4 -hls_playlist_type event`), marqueur `complet` ;
  ménage > 7 jours ; un dossier sans marqueur est repris de zéro ;
- ffmpeg embarqué (sans libx264) : **libopenh264 480p** (`-b:v 2M -pix_fmt yuv420p -threads 2
  -g 50 -vf scale=-2:'min(480,ih)'`), audio AAC 192k ; **`-g 50`** : sans lui libopenh264
  n'émet pas d'image clé périodique sur certains épisodes (18x10 : une seule en 90 s) → un seul
  segment → playlist écrite seulement à la fin ;
- **copie H.264 supprimée** : le décodeur des navigateurs refuse ces flux 1080p50
  (`PIPELINE_ERROR_DECODE`) — tout passe en recodage, directement ;
- progression : `-progress pipe:1` (`out_time_us`) rapporté à la durée ffprobe ; `/prepare`
  répond tout de suite, la page sonde toutes les 700 ms et démarre dès le premier segment ;
- un seul forçage par fichier (`_transcodage`), arrêt volontaire (`_arrets`, checked avant
  ffmpeg), `Wait(20000)` le temps que la tâche annulée termine ses ffprobe, continuation protégée
  (n'efface plus `_enCours` de la nouvelle tâche), **`TuerFfmpegOrphelins`** au démarrage (le
  service tué par la tâche planifiée ne tue pas ses enfants) ;
- `/stop` : tue ffmpeg, efface le cache ; appelé par le bouton Arrêter et par un
  `navigator.sendBeacon` sur `pagehide` (fermeture d'onglet) ; route hors session (cookie
  expiré) ; **session glissante** (chaque requête valide prolonge de 15 min) pour qu'une lecture
  de 40 min ne coupe pas à 15 min ; traces `stop reçu` / `stop : chemin refusé` ;
- journal dédié `MediaMonitor.Stream.log` (toujours écrit, même service log coupé), vidé au
  démarrage (`ClearTrace`) comme `MediaMonitor.Service.log` et `MediaMonitor.Schedule.log`.

**HLS côté navigateur** : `hls.js` 1.5.20 light embarqué (`Resources/Js/hls.min.js`, servi par
`/resources/js/`), `startPosition: 0` (playlist EVENT sans ENDLIST sinon traitée comme direct).
**Patch AAC-LC** dans `getAudioConfig` : sur Chrome/Edge, hls.js déclarait l'AAC en HE-AAC
(`mp4a.40.5`) — le décodeur de Chromium se verrouille alors en mode SBR sur certains flux (trame
de silence aux discontinuités) et la voix tombe d'une octave ; on déclare l'AAC-LC (`a=2`).

**Page de lecture** (`PlayPage.html`) : `<video>` contrôles natifs, barre sombre
(`color-scheme: dark` **sur #lecteur seulement** — sur `html, body` il rend le canvas de l'iframe
opaque → cadre noir), bouton Arrêter avec carré CSS à la hauteur d'une majuscule, PiP désactivé
(`disablepictureinpicture`), lecture automatique (`MANIFEST_PARSED`), titre masqué dans l'iframe.

**Visualiseur audio** : détecté par `videoWidth === 0` sur `loadedmetadata` → canvas + WebAudio
`AnalyserNode` (fftSize 2048) : anneau de spectre (96 barres, teinte qui tourne) + onde centrale,
traînée par `destination-out` ; cadre bleu à fond noir, reste de l'iframe transparent.

**Popup d'infos** (`InfoPage.html`) : clic sur ▶ Lire → la popup s'élargit (600 → **1500 px**, ~2,5×)
en deux colonnes — infos à gauche (560 px), lecteur en iframe à droite — et le lecteur démarre
seul ; **■ Arrêter** rend sa forme à la popup (`window.parent.fermerLecteur`) ; croix de fermeture
toujours à droite (place réservée au-dessus du lecteur) ; **durée affichée** dans la fiche
(`DurationText`, déjà calculé par ffprobe via `FileAnalyzer`) ; switch log MediaMonitor persisté
dans `MediaMonitor.config` (`LogEnabled`, défaut false) et relu au démarrage du service.

Commits `a9958b4`, `e48bb9a`, `b6cd6a0`.

### Session 2026-12-19 (nuit) — le chantier Windows-1252 refermé

Au relevé du 25/11 : 124 fichiers en Windows-1252. Au 19/12 : 82. Tous convertis en **UTF-8 avec
BOM**, dossier par dossier, chacun commité après contrôle :

| Dossier | Fichiers |
|---|---|
| AndroidClient | 5 |
| NetMonitor | 20 |
| RomMonitor | 15 |
| MCEMonitorClient | 12 |
| SystemMonitor | 11 |
| Autotrad | 9 |
| StopMonitor | 4 |
| MCEMonitor.Languages, MCEMonitor.UI, WakeMonitor, racine (licence, ps1) | 5 |

Méthode : décodage Windows-1252 → réécriture UTF-8 avec BOM (script `_outils`), contrôle qu'aucun
`U+FFFD` n'apparaît, relecture du diff (accents + BOM seulement), compilation des projets touchés.
Au total : **641 fichiers texte, 339 avec BOM, 302 UTF-8 sans BOM, 0 non-UTF-8**.

Accents réparés en passant (préexistants en `U+FFFD`, retrouvés dans une version saine antérieure) :
`RomMonitor.UI.csproj` (3), `MCEMonitorClient.Tray.csproj` (1), `SystemMonitor\Web\WebHandler.cs`
(13, depuis `0625eeb`), `docs/assets/style.css` (12, depuis `3fd44ad`).

Les trois `U+FFFD` restants sont dans `TODO-archive-2026-11.md` : ce sont des citations de l'ancien
journal qui illustrent la corruption — laissés tels quels.

### Session 2026-12-19 (soir) — le processus d'une sortie, et WakeMonitor remis d'équerre

**NetMonitor : qui provoque une sortie ?** Un paquet vu par WinDivert ne porte pas de PID :
l'alerte sortante restait « Network Packet », sans processus, chemin ni PID dans la fiche.

- `SocketOwner` (iphlpapi : `GetExtendedTcpTable` / `GetExtendedUdpTable`, OWNER_PID) :
  propriétaire d'une connexion par ses extrémités ; à défaut, le processus qui écoute le port
  local ; `EstEnEcoute(port)` (état LISTEN). `ProcessResolver.ResolvePath` (chemin complet).
- `RaiseIntrusionPacket` : paquet sortant → PID, nom, chemin renseignés ; paquets sortants d'une
  IP déjà bloquée → recherche au plus toutes les 5 s et complément de l'alerte existante
  (`CompleterProcessusAlerte`, trace `[PROCESS]`) ; ETW sur IP bloquée → même complément.
- `GetIpDetails` : le PID prend le dernier événement qui en porte un.

**Le vrai sens d'un paquet.** Un paquet local → IP blacklistée était toujours « sortant ». Sur un
port d'écoute (3306 = MySQL…), c'est en fait la réponse à une connexion entrante — c'est l'autre qui
a demandé. `BlacklistIpDetector.Inspect` : SYN seul → « Connexion sortante » ; autre paquet d'un
port d'écoute → « Réponse à une connexion entrante d'une IP blacklistée » ; sinon « Trafic sortant ».
Drapeau `EstReponse` jusqu'à la fiche : la ligne Sens dit « Sortant — réponse à une connexion
entrante ».

**WakeMonitor.**
- Lecture de l'événement Power-Troubleshooter 1 par ses champs **XML** (SleepTime, WakeTime,
  WakeSourceType, WakeSourceText, WakeTimerOwner, durées d'hibernation) au lieu du texte localisé.
- Verdict WOL honnête : `LegacyWolDetector` ne dit plus « WOL » sans test, la fausse « IP source »
  lue dans `arp -a` est retirée (Windows ne journalise pas l'émetteur d'une trame magique), la
  liste `AllowedWolMacs` ne sert plus de whitelist de source. En hibernation (S4), la demande
  est reçue par le BIOS : verdict « hibernation », pas WOL probable.
- Réveil depuis une **veille normale (S3)** : Windows n'écrit pas d'événement Power-Troubleshooter
  sur MCE11-SALON (les seuls événements 1 viennent de l'hibernation ; vérifié sur l'historique —
  les lancements passés de la tâche tombent tous sur des réveils S4, ce n'était pas une régression).
  La tâche couvre maintenant aussi `Kernel-Power 130/131` ; `WakeEventReader` lit la reprise S3
  (heure du 130/131, endormissement = dernier Kernel-Power 42), verdict « Veille S3 ».
- Les six cases de l'onglet WakeMonitor (`WakeMonitor.config`) étaient enregistrées sans effet :
  rebranchées sur le corps du mail ; le journal garde tout.
- Log enrichi (Veille / Source / Verdict) ; suppressions : diagnostics morts (Timer, System,
  KernelEvent, Driver, Network, USB), ArpResolver/WolIpDetector, WakeCauseDetector,
  WakeTimerDetector, WOLLogHelper, WOLSuspectLogHelper, paquet TaskScheduler. La supposition
  « Périphérique USB (probablement HID) » retirée : une cause inconnue reste Inconnue.

### Session 2026-12-19 — le réseau AS, la fiche en PDF, et la carte derrière le globe

**L'arbre du réseau (AS) dans la fiche d'IP** (WPF et web, popup élargie à 760 px).
`AsnInfoService` interroge RIPE Stat (gratuit, sans clé) : `prefix-overview` pour l'AS et le
préfixe, `asn-neighbours` pour les voisins (left = amonts, right = avals, uncertain = pairs),
`asn-neighbours` rejoué sur les 3 principaux amonts (« amonts des amonts »), noms via PeeringDB
en un appel groupé. Cache 6 h par AS, 24 h par IP. Le 19/12, `prefix-overview` a servi une
journée un instantané vide (`announced=false`, `asns=[]`) : repli sur `network-info` (même API,
donne encore AS + préfixe), et plus de cache négatif (un AS = 0 restait 24 h en cache).

Le dessin : `ArbreAs` en WPF (`OnRender`, comme GlobePays) et SVG en web — boîtes arrondies
reliées par des courbes de Bézier (bleu pour les amonts, orange pour les avals), 4 boîtes par
rangée plus une boîte « +N autres » en pointillés, étiquettes à gauche, thème clair/sombre en WPF.
La section Réseau (AS) est la **première** de la fiche, juste sous le globe. L'AS se résout en
arrière-plan : la fiche se rafraîchit seule (polling 700 ms, 15 s max) jusqu'à son arrivée.
Défaut de rendu web attrapé au zoom : le `viewBox` collait au contenu et rognait le bord bas des
boîtes — marge de 2 px ajoutée.

**Le bouton « Copier » retiré** (redondant avec le PDF).

**L'export PDF de la fiche** : `PdfFicheIp` (A4 paysage) — en-tête, dessin de l'arbre, puis les
listes **Autres amonts / Autres avals** (ceux qui ne tiennent pas dans le dessin) sur deux
colonnes, puis toutes les sections. `AsnInfoService` garde désormais tous les amonts et avals
(plafond 200 au lieu de 8) pour ces listes. IPC `export-fiche-ip`, route web `/ip-details-pdf`
servie en `inline` (le navigateur l'ouvre dans un onglet), bouton « Exporter la fiche » en WPF
et dans la modale web ; côté UI, le PDF est écrit dans %TEMP%\MCEMonitor\Fiches et ouvert dans
le lecteur par défaut.

**La carte de fond derrière le globe** : `CartePays` en WPF et `dessinerFondCarteIp` en web —
projection équirectangulaire centrée sur le pays (avec le facteur cos(latitude) pour ne plus
écraser l'image), pays cible en couleur de sévérité, autres très pâles, fondu à gauche sous le
texte, ombre sous le globe (ellipse en dégradé radial + DropShadow Direction 270 en WPF,
drop-shadow CSS en web). Les polygones sont ceux de `countries.geojson` déjà chargés par le globe.

### Session 2026-12-18 (suite) — l'origine du blocage fait foi, et le sens du trafic

**Le bandeau se contredisait avec la fiche.** Sur une IP bloquée dont l'origine du blocage
était Unknown, le bandeau affichait BLACKLIST en rouge sombre pendant que la section Blocage
disait « Origine : Unknown ». Deux causes :

- l'origine du bandeau empruntait celle du **dernier événement** quand celle du blocage était
  Unknown — or un événement est un instantané daté, et celui-ci gardait Blacklist alors que
  l'IP était sortie de la liste depuis. Le blocage, lui, avait été réévalué à Unknown.
  Corrigé : le repli sur le dernier événement ne s'applique plus **qu'aux IP non bloquées** ;
  pour une IP bloquée, seule l'origine du blocage fait foi (bandeau gris INCONNU, comme la
  ligne Origine).

**Le sens du trafic était toujours entrant.** `BlockIp` créait l'entrée bloquée avec
`IsOutbound = false` en dur : le tableau des IP bloquées affichait ▼ même quand la raison
disait « Trafic sortant vers une IP blacklistée ». La popup, elle, affichait juste « Sortant »
parce qu'elle fait `bloque.IsOutbound || derniere.IsOutbound`. `BlockIp` accepte maintenant
`isOutbound`, copié depuis l'événement aux deux appels automatiques (`AddIntrusion`,
`DeciderBlocageReportee`) ; les blocages manuels gardent false. Les entrées déjà bloquées
ne sont pas corrigées (Christophe : « c'est bon »).

**Contrôle des badges sur 509 IP bloquées** : 332 Blacklist, 123 Scanner, 12 Crawler,
42 Unknown, **0 Bot**. Aucune IP dans les plages Google officielles de robots (common,
special, user) — les IP Google Cloud bloquées (35.210.x, 35.206.x…) sont des VMs de clients,
pas des robots : Blacklist est correct. 466 IP sur 509 correspondent exactement au scorer ;
les 43 écarts sont tous Blacklist ↔ Unknown, dus à la liste IPsum qui bouge (27 sorties de
la liste, 16 entrées depuis). Laissé tel quel.

### Session 2026-12-18 — la fiche d'IP au propre : le « i » voyant, le bandeau d'origine

**Le « i » des tableaux WPF** était centré mais discret. Le premier essai (un Path dans une
Viewbox) était mal centré — un Path sans largeur se fait tirer d'un côté par la Viewbox.
Remplacé par un Grid 16×16 avec une Ellipse et un Rectangle centrés. Puis agrandi : la
Viewbox passe de 10 à **13 px**, le point de 2,2 à 2,8, le trait à 2,8 × 7,4. Sur la page
web, les icônes SVG « i » et « + » passent de 16 à **18 px**, cercle et traits épaissis.

**Le bandeau d'origine** (WPF et web) : l'en-tête de la fiche prend la couleur du badge
« Origine » du tableau — violet Scanner, rouge sombre Blacklist, bleu Microsoft, orange
Cloudflare… — et écrit le type en **gras à droite**, avant la croix. Titre, icône et croix
suivent l'encre (blanc sur fond sombre, noir sur Bot et Whitelist). Nouveau champ `Origine`
dans `IpDetails`, le DTO et la réponse `/ip-details`.

**La popup a été séparée en zones**, pareil sur la page web : deux filets pleine largeur
(sous l'en-tête, sous le globe — écarté de 14 px), le globe sur le **fond du thème**, et le
dégradé de sévérité seulement à partir de **Blocage**. En thème clair, les teintes sombres
du dégradé faisaient un **voile noir** : passé en teintes pastel (rosé, orangé, jaune pâle,
vert pâle). Le globe prend un rendu clair (océan bleu pâle, terres gris-bleu, limbe gris).
La croix de fermeture recevait le gris du style : elle suit maintenant l'encre du bandeau.

### Session 2026-12-17 (fin) — une IP Amazon dans 52/8 n'est plus protégée comme Microsoft

IP 52.36.5.236 (Amazon) restait bloquée en **ToCheck** sans jamais pouvoir être bloquée :
`MicrosoftNetworks` porte des préfixes volontairement larges (20/8, 40/8, 52/8) que le JSON
officiel filtre ensuite, mais 52.0.0.0/8 est aussi une plage d'Amazon. Une IP AWS qui y tombe
arrivait donc en « Microsoft-like » au reclassement — et, parce que `IsCriticalIp` s'appuyait
sur la même liste, restait en attente de décision.

Corrigé : `ReclassifySeverity` laisse les IP Amazon suivre le classement commun
(`_awsRanges?.IsAwsIp(remoteIp) != true` pour ToCheck), et une IP de la liste noire rend
Critical même si sa sévérité enregistrée était ToCheck (6 bis). `IsCriticalIp` ne couvre
plus que Cloudflare, le réseau local et 1.1.1.1 ; la protection Microsoft est portée par
la liste officielle (`_msRanges`), que `BlockIp` et le filtre des processus en attente
consultent maintenant séparément. Commit `2b028cb`, pas encore publié — 3.7.1 en attente.

### Session 2026-12-17 (soir) — le site, vu par Google

Le site mcemonitor.org est inscrit dans Google Search Console. **L'icône n'était pas prise** :
le favicon SVG est ignoré pour les résultats de recherche, et les deux PNG déclarés (32 et
180 px) ne sont pas des multiples de 48 — la seule dimension qu'il accepte. Et aucun logo n'était
déclaré dans le `<head>`.

**Corrigé** : cinq PNG dérivés de `favicon.svg` — 48, 96, 144, 192 et 512 px — déclarés un par un
avec leur taille ; un bloc **JSON-LD `Organization`** qui nomme le logo et ses dimensions ; et un
**`favicon.ico`** multi-tailles (16/32/48) à la racine, ce que Google et les navigateurs consultent
par défaut. L'icône 192 était sortie tronquée de la première génération — refaite.

**Le reste du `<head>`** : `<meta name="description">`, `<link rel="canonical">`, balises
**Open Graph** et **Twitter Card** (image de partage : la capture NetMonitor, 1500 × 851).
`docs/robots.txt` autorise tout et pointe vers un **`docs/sitemap.xml`** qui déclare la racine et
`netmonitor-schema.html` — les ancres `#…` ne sont pas des adresses distinctes pour un moteur.

**Les sitelinks** (les onglets sous le résultat) sont automatiques et demandent des **adresses
propres par page** : le site est une page unique à ancres JS, donc Google n'y voit qu'une page.
Chantier possible : générer de vraies pages statiques `/documentation/`, `/telechargements/`,
`/captures/`, `/sujets/netmonitor/`, chacune avec son titre et sa description.

**Délai** : quelques jours à deux semaines pour l'icône dans les résultats.

### Session 2026-12-17 (suite) — la release 3.7.0, et la question de l'audit

**La 3.7.0 est publiée** : la fiche d'IP, le globe, les couleurs de niveau, les icônes SVG, la
page de lecture du schéma. Tag `v3.7.0` sur `29d8b8f`, `MCEMonitorSetup-3.7.0.0.exe` (110 Mo) et
`MCEMonitorClient-3.7.0.apk` (37 Mo), marquée Latest.

**Question de l'audit — une limite à 10 accès ?** Non, aucune dans le code. Le compteur d'une
ligne est `g.Count()` sur un groupe `Pid | RemoteIp | LocalPort | RemotePort | ProcessName` :
c'est le nombre de paquets d'**une connexion**, et chaque connexion ouvre un port local différent,
donc une ligne par connexion. Un échange TLS court fait une dizaine de paquets — d'où ces 10
partout. Seuil 10+ = changement de couleur du badge (`c10`), rien de plus. Christophe a
choisi de laisser le découpage tel quel.

### Session 2026-12-17 — le globe et les couleurs sur la page web

La modale **« Détail de l’adresse »** de la page web rattrape la popup WPF : en haut, le pays en
26 px gras à gauche et un globe (canvas 190 px, rendu 380 px) à droite ; en fond, un dégradé
vertical selon la sévérité la plus grave — rouge sombre (Critical, High), orange (Warning), ambre
(Info, ToCheck), vert (Safe, Whitelisted, Trusted, Bot, Crawler). Le globe tourne en 900 ms vers
le pays, tour le plus court, avec un ease-in-out.

Le globe web lit `countries.geojson` (déjà servi par `/Data/`), projette en orthographique et ne
dessine que la face visible. Un défaut attrapé au rendu de contrôle : la fin visible d’un anneau
se reliait au début du suivant (`trace` jamais remis à zéro), ce qui traçait un long triangle rouge
de la Guyane vers la métropole. Corrigé par un `trace = false` en tête de chaque anneau.

**Le pays prend la couleur du niveau**, en WPF comme sur le web : rouge pour du critique, orange
pour un avertissement, vert pour du sûr. Sévérité inconnue → on garde la couleur précédente plutôt
que d’inventer un vert. En WPF, `GlobePays.CentrerSur` prend un troisième paramètre (la sévérité) ;
côté web, `severitePlusGraveIp(d)` est partagée entre le fond et le globe.

### Session 2026-12-16 (soir) — la fiche d'IP, et son globe

Un bouton **+** à côté du **i** dans les cinq tableaux WPF et dans les six tableaux de la page web :
il ouvre la fiche complète de l'adresse. Le service rassemble tout ce qu'il sait dans
`NetMonitorEngine.GetIpDetails(ip)` — blocage, tentatives, historique, alertes ignorées, ports,
processus, géolocalisation, listes — servi par la commande IPC `get-ip-details` et la route web
`GET /ip-details?ip=`.

**La fiche WPF** (`FenetreDetailsIp`), cinq sections à icônes Segoe MDL2 : Blocage, Activité,
Connexion (sens, ports, processus, chemin, PID), Géolocalisation, Listes et confiance. Boutons
Copier et Fermer, séparateurs entre sections, barre de défilement au thème du module. Le fond
entier prend un dégradé vertical selon la sévérité la plus grave : vert (safe), orange
(avertissement), rouge (critique). L'en-tête est devenu translucide pour le laisser passer.

**Le globe** (`GlobePays.cs`, FrameworkElement) : en haut de la fiche, le pays en 26 px gras à
gauche, la sphère à droite — projection orthographique des 177 pays de `countries.geojson` (déjà
dans ProgramData), pays cible rempli en rouge, rotation de 900 ms vers son centre, fond dégradé
bleu nuit → noir. Centre calculé sur le plus grand anneau (la métropole, pas l'île lointaine).
Code ISO : `ISO_A2_EH` d'abord, `ISO_A2` vaut `-99` pour la France.

**La page web** : la modale `modalIpDetails`, chargée par `fetch('/ip-details?ip=')`. Les deux
icônes sont des SVG en ligne (cercle + i, cercle + +), colonne Info élargie de 32 à 64 px dans les
six tableaux, scrollbar de modale aux couleurs des tableaux, séparateurs CSS entre sections.

**Corrections** : colonne du processus de « Processus en attente » revenue de 80 à 45 px ; colonne
d'« IP bloquées » passée à 80 (elle était restée à 45) ; piles de boutons centrées ; `+` redessiné
en `Path`/`Viewbox` (WPF) et en SVG (web) car le glyphe penchait ; les alertes ignorées (`_auditHistory`)
sont désormais lues par `GetIpDetails` pour le processus et les ports des lignes d'audit.

**Commits** : à poser avec le présent commit.

**À faire** : la page web n'a ni globe ni fond coloré selon la sévérité — l'UI WPF seule les porte.
À ajouter si l'on veut la parité.

### Session 2026-12-16 — la mise à jour passe par l'assistant, et la 3.6.2

Premier essai réel de la mise à jour de la 3.6.0 : le téléchargement se fait, l'installeur Inno
s'ouvre en silence et installe — mais rien ne redémarre. Trois reproches, trois corrections.

**La fenêtre de progression mentait** : « Installation terminée. » après un simple téléchargement.
`FenetreTelechargement` accepte maintenant ses propres textes — « Téléchargement terminé. » et un
bouton **Installer** pour la mise à jour, « Installation terminée. » et « Fermer » pour lego et
Caddy, qui installent vraiment. Seul un clic sur « Installer » lance l'installateur.

**Le mode silencieux est abandonné.** L'interface lance l'installeur sans arguments : l'assistant
s'ouvre, la page des composants montre MCEMonitor Client coché par défaut, et la dernière page
propose de rouvrir MCEMonitor. Le mécanisme `/RELAUNCH` de la veille est retiré avec lui.

**Les services ne sont pas relancés automatiquement.** Première tentative : dix `schtasks /Run` en
fin de `[Run]` — refusée par Christophe, on ne sait pas lesquels tournaient avant. L'installeur
reste comme il était ; l'utilisateur relance ce qu'il veut dans MCEMonitor, et le texte de la
fenêtre le dit.

**`--force-update`** : la vérification au démarrage part même case décochée, et accepte la dernière
publication même quand c'est la version installée — la popup demande « La réinstaller ? ». De quoi
éprouver la chaîne sans publier un numéro de plus.

**Les arguments de démarrage sont documentés** dans le README : `--run-scheduled`, `--renew-cert`,
`--update-ddns`, `--run-gateway`, `--force-update`, `-lang`. Et `-fr` / `-en` remarchent : c'était
une régression du portage WPF — le WinForms lisait `-EN` et `-FR`, remplacés par le seul `-lang` en
3.0.0. Le drapeau accepte les formes courtes et `-lang fr` comme `-lang fr-FR`.

**Versions** : tag `v3.6.1` posé puis jamais publié — GitVersion a donné 3.6.2 au commit suivant,
et on a publié **3.6.2** (`MCEMonitorSetup-3.6.2.0.exe` + `MCEMonitorClient-3.6.2.apk`). La 3.6.0
reste en ligne, à la demande de Christophe.

**Le site** gagne le schéma du fonctionnement de NetMonitor (`docs/assets/images/netmonitor-fonctionnement.svg`),
centré sur fond sombre en pleine page.

**Commits** : `2f873fb`, `38a9702`, `bfef40e`, `b61ff6d`, `00e5b91`.

**À vérifier** : relancer la compilation — le binaire installé date de 17 h 32, antérieur au commit
de `-fr`/`-en` (18 h 01). Puis essayer `MCEMonitor.exe -en` : le journal doit dire « langue en-GB ».

### Session 2026-12-15 (fin) — la 3.6.0 publiée, puis reprise

Premier essai de mise à jour depuis l'interface : le téléchargement se fait, l'installeur Inno
s'ouvre en mode silencieux, installe — et ne relance rien. Cause : `skipifsilent` sur la ligne
[Run] de MCEMonitor.exe. /SILENT ne relance ni n'ouvre rien, c'est le drapeau qui le dit.

Correction : un paramètre `/RELAUNCH`, lu par une fonction `DemandeRelance()` dans
[Code]. La ligne devient `Check: (not WizardSilent) or DemandeRelance();` avec `nowait`.
Installation normale : relance comme avant, par la case du dernier écran. Mise à jour silencieuse :
relance seulement si l'interface l'a demandé — elle passe désormais `/SILENT /NORESTART /RELAUNCH`.
Sous UAC l'installeur est déjà administrateur : `shellexec` relance MCEMonitor avec les mêmes
droits. Le script Inno a été validé avec ISCC (58 s).

Choix : refaire la 3.6.0 plutôt qu'une 3.6.1 — tag `v3.6.0` déplacé (forcé) sur `28adc8e`, commit
`8e91b77`, installeur recompilé (21 h 24) et remplacé sur la release par `gh release upload --clobber`.
L'APK n'a pas changé.

### Session 2026-12-15 (soir, suite) — la mise à jour depuis l'interface, et la 3.6.0

L'onglet « À propos » de MCEMonitor gagne une case **Recevoir les mises à jour automatiquement**,
cochée par défaut, et un bouton **Vérifier les mises à jour**. Le réglage vit dans
`maj-ui.config`, dans ProgramData, comme `theme-ui.config`.

`GestionnaireMaj` interroge `releases/latest` sur GitHub — dépôt public, aucun jeton — et compare
le numéro de version seul. Une requête par lancement, seulement si la case est cochée. Quand une
version plus récente existe, une boîte demande si on veut la télécharger ; la fenêtre de
progression existante télécharge l'installeur dans `%TEMP%\MCEMonitor`, puis `/SILENT /NORESTART`
le lance et l'interface se ferme pour libérer ses fichiers. L'APK Android est signalé sans être
installé.

Chaque module annonce désormais sa version HTTP dans un en-tête `X-MCEMonitor-Version`, posé sur
toutes les réponses — le 401 compris, celui que la fenêtre « Autres serveurs » lit pour identifier
le module par son realm. Une classe `VersionHttp` par service (les modules sont indépendants) lit
`AssemblyInformationalVersion` et n'en garde que le numéro. L'interface affiche une colonne
Version entre le port et l'adresse publiée. Le texte à côté du bouton de rafraîchissement ne
donne plus que le décompte : « 4 module(s) trouvé(s). »

L'intitulé du bilan mail prend l'intervalle réglé, en heures — `(2h)`, `(0h30)`, `(0h14)` — au
lieu du « (2h) » câblé en dur.

**Commits** : `50ac511`, `0f7d93f`, `8268055`, `22c2df5`.

**Le tag passe en 3.6.0** : la suite passe de l'installation manuelle à la mise à jour depuis
l'interface — un changement de série, pas un simple correctif.

### Session 2026-12-15 (soir) — une rafale ne reconstruit plus le pare-feu

Chaque blocage ou déblocage réécrivait toutes les règles — suppression puis recréation, quatre
secondes à chaque fois. Seize scanners libérés d'affilée faisaient seize reconstructions, une
minute d'attente, et un Q9550 qui hurlait.

Le moteur demande désormais la réécriture au lieu de la faire : chaque demande repousse une
minuterie d'une demi-seconde, et la liste finale est écrite une seule fois. `DemanderSyncPareFus` et
`AppliquerSyncPareFus`, dans `NetMonitorEngine`. `BlockIp` et `UnblockIp` n'attendent plus le verdict du
pare-feu — la fabrication a lieu après leur retour, un échec reste journalisé. À l'arrêt, une
réécriture en attente est appliquée avant de partir. Les quatre autres appels restent synchrones :
examen du démarrage, vidage complet, réinitialisation — des opérations uniques, pas des rafales.

**Commit** : `4b383cd`.

**Décisions** : trois chantiers retirés de la liste le même jour — orphelins DNS, fournisseur GeoIP de
rechange, finitions du PDF.

### Session 2026-12-15 — le bilan par e-mail se règle, et se coupe

NetMonitor envoyait son bilan toutes les deux heures, câblé en dur, sans moyen de le changer
ni de l'arrêter. Une carte « Bilan par e-mail » dans les réglages : une case pour l'activer ou le
couper, un champ pour l'intervalle en minutes (120 par défaut, une minute au minimum, validé à
l'enregistrement).

Deux clés nouvelles dans `NetMonitor.config` — `EmailDigestEnabled`, `EmailDigestIntervalMinutes` — lues par
`Load()` et par `Reload()`. C'est le second que j'avais oublié : changer l'intervalle ne prenait effet
qu'au redémarrage, sans un mot pour le dire. `Reload()` est désormais tracé au journal :
`[EMAIL-DIGEST] Réglage changé : bilan activé, intervalle 5 → 2 min`. `Save()` écrit les deux clés aussi.

Bilan coupé, la file ne grossit plus : `Enqueue` sort tout de suite, l'historique et l'interface gardent
les alertes. Le serveur SMTP reste dans `email.config`, commun à toute la suite. La case utilise le
style normal de l'application, pas la pastille verte des cases de blocage.

**Commit** : `8e3c948`.


### Session 2026-12-13 (matin) — la chaîne de décision, et son filet

Partis d'une question simple — « pourquoi cette IP en attente n'a-t-elle pas été bloquée ? » —
on a fini par démonter toute la chaîne de décision. Un journal de MCE-SERVER a servi de fil
conducteur du début à la fin.

**Quatre défauts s'enchaînaient.** La garde « ne jamais bloquer Microsoft » ne lisait que
`TrustedList`, champ rempli par un seul chemin : une adresse de la liste officielle dont les
préfixes ne sont pas « Microsoft-like » arrivait avec un champ vide. La vérification « scanner
connu » écrasait ensuite la sévérité en `Trusted`, effaçant le `Safe` qui venait d'être décidé. Le
blocage d'un scanner connu ne regardait pas la sévérité. Et une réévaluation `Safe` ne rendait pas
un blocage caduc si l'IP figurait encore dans IPsum.

**Deux manques autour.** Au démarrage, les alertes de moins de 24 h étaient reprises sans être
jugées — une IP bloquable restait sans règle, une alerte blanchie restait affichée. Sur le
serveur, **21 des 25 actives étaient des alertes blanchies**. Et un verdict de confiance entrait
dans les actives au fil de l'eau : une IP Microsoft y a dormi huit heures.

**La décision différée programme désormais sa propre reprise.** Ma première version attendait
un paquet suivant pour statuer — faux : une IP qui frappe six fois en une seconde puis se tait
ne revient jamais. Six IPs sont restées sans blocage une nuit entière. Trente secondes après la
première alerte, la décision est reprise avec ce que l'enrichissement a rapporté.

**L'examen du démarrage tourne après Start()**, et non plus pendant `LoadHistory` : les plages
officielles sont chargées, et le classement est refait au lieu de croire un drapeau enregistré.
Une IP dont l'identité reste inconnue passe par la décision différée au lieu d'être bloquée
d'office — c'est ainsi qu'ONYPHE, whitelistée, a cessé d'être coupée par le pare-feu.

**La case « bloquer les scanners » vaut dans les deux sens.** Cochée, un scanner de la liste est
bloqué même reconnu tard, et la réévaluation ne le relâche pas ; décochée, il redevient
relâchable même encore présent dans IPsum. Vérifié sur le serveur : seize scanners libérés,
puis zéro obsolète une fois la case recochée.

**Quatre fonctions de correspondance ramenées à une.** Le moteur cherchait le mot dans la
chaîne, le calculateur exigeait un domaine, le service des scanners interrogeait le nom inverse :
la même IP pouvait être reconnue ici et pas là. `PatternMatcher` porte désormais la règle unique —
domaine strict partout, rapprochement par nom de fournisseur sur demande, réservé aux scanners.
**Cent trente lignes en moins.**

La bascule a révélé un dernier cas : `ReclassifySeverity` appliquait encore le rapprochement
souple aux motifs sûrs. Le défaut du matin y vivait toujours, plus discret — une IP Google
aurait pu être blanchie trente secondes après son alerte.

**Un filet, enfin.** Projet `Tests/NetMonitor.Tests`, hors de la solution et de `build.bat` :
vingt-six cas, éprouvés en réintroduisant chaque défaut pour les voir tomber. Une méthode
d'amorçage `SeedRanges` sur les services de plages permet de tester Microsoft et Google sans
passer par ProgramData. Un test a même révélé une contradiction : le commentaire promettait
« *.domaine : le sous-domaine uniquement » quand le code acceptait aussi le domaine nu.

**Commits** : `5928ce6`, `2a95f02`, `d0b3045`, `037c512`, `bc89e4d`.

**Reste ouvert** :

- trois lignes d'alerte pour un seul paquet (`entrant`, `sortant`, `entrant` dans la même seconde) ;
- chaque changement réécrit tout le pare-feu — quatre secondes par blocage, une minute pour seize
  déblocages. À traiter dans une session dédiée, avec un vrai scan sous les yeux ;
- la règle des robots du calculateur reste plus stricte que celle du moteur : l'aligner ferait
  passer des IP de `Critical` bloquées à `Crawler` non bloquées. Choix de sécurité, à trancher ;
- l'idée d'un numéro d'AS pour reconnaître les scanners (Shadowserver est AS22168, 26 préfixes)
  n'a pas été suivie : `ipwho.is` le renvoie déjà dans `connection.asn`, et nous l'ignorons ;
- une **3.5.7** embarquerait tout ceci : la 3.5.6 publiée le 12 à 14 h 21 ne contient rien de ces
  deux journées.

### Session 2026-12-12 (soir) — la chaîne de décision

**Release 3.5.6 HTTPS.** Les notes des 3.5.2 et 3.5.5 fusionnées, plus tout ce qui a suivi :
l'accès distant, la fenêtre de niveaux, NetMonitor, RomMonitor, MediaMonitor, le site. Tag
`v3.5.6`, installateur et APK joints, et les deux anciennes releases supprimées — leurs tags
restent, l'historique est intact.

**L'historique web respirait mal.** Huit de ses quatorze colonnes étaient en pourcentage, seules
les autres tables de la page sont en pixels : en réduisant la fenêtre, Pays, FAI et Organisation
— les seules sans largeur déclarée — encaissaient tout le rétrécissement, et rien ne défilait.
Les quatorze colonnes passent en pixels, environ 1150 px de largeur naturelle.

**La chaîne de décision de NetMonitor, remise d'aplomb.** Un journal de MCE-SERVER a montré une IP
Microsoft bloquée par le pare-feu et des scanners whitelistés traités comme des intrus. Quatre
défauts s'enchaînaient :

- la garde « ne jamais bloquer Microsoft » ne lisait que `TrustedList`, champ rempli par un seul
  chemin — une adresse de la liste officielle dont les préfixes ne sont pas « Microsoft-like »
  arrivait avec un champ vide, et rien ne l'arrêtait. Elle lit désormais la liste elle-même ;
- la vérification « scanner connu » écrasait ensuite la sévérité en `Trusted`, effaçant le `Safe` qui
  venait d'être décidé. `Safe` et `Whitelisted` rejoignent `Bot` et `Crawler` parmi les sévérités
  protégées, et la raison de confiance n'est plus remplacée ;
- le blocage attend désormais une rencontre quand l'identité de l'IP est inconnue : trente secondes
  de sursis pour laisser la géolocalisation arriver, puis on bloque comme avant. Une seule
  réécriture du pare-feu, pas une par IP ;
- une réévaluation `Safe` rend un blocage caduc même si l'IP figure encore dans IPsum.

Deux manques autour : au démarrage, les alertes de moins de 24 h sont réexaminées — une IP
bloquable restée sans règle est bloquée d'un coup, et les verdicts de confiance quittent les
actives. Sur MCE-SERVER, **21 des 25 actives étaient des alertes blanchies**. Et un verdict `Safe` ou
`Whitelisted` ne rejoint plus les actives en cours d'exécution : il part directement dans les ignorées.

**Commit** : `728af30`.

**Reste ouvert** :

- `ScannerPatterns` dans `NetMonitor.config` sur MCE-SERVER contient un motif qui reconnaît
  « Microsoft Corporation ». À vérifier — le marquage ne change plus la sévérité, mais on ne sait
  pas d'où il vient ;
- trois lignes d'alerte pour un seul événement (`entrant`, `sortant`, `entrant` dans la même seconde) :
  du bruit qui gonfle le bilan périodique ;
- chaque changement réécrit tout le pare-feu — 126 règles supprimées puis recréées, quatre secondes
  par blocage. Sur une rafale, ça se sentirait.

### Session 2026-12-12 (suite) — le processus qu'on cesse de contrôler

**« Toujours autoriser ».** La liste blanche comparait l'empreinte du binaire : une recompilation
la change, et le processus revenait en examen. DVBViewer comme tous les exécutables de MCEMonitor
y passaient à chaque build — un bruit qui finissait par masquer les vraies alertes.

Une entrée peut désormais porter `ConfianceParChemin` : le chemin seul est comparé, ni empreinte ni
signature. Trois portes pour la poser — un bouton dans la fenêtre, le même sur la page web, et la
route `/allow-process-path` en POST — et une seule implémentation derrière.

La confirmation dit ce qu'on perd, et rappelle le retour en arrière. La liste blanche, dans
l'interface comme sur le web, affiche « Autorisé par chemin » là où l'éditeur manque : on sait quoi
retirer pour reprendre le contrôle. Vérifié à la compilation suivante — les exe MCEMonitor passent
sans alerte.

**Un point de sélection dans les neuf tableaux.** La page web marque le processus choisi par un
bouton radio ; la fenêtre ne montrait que le surlignage de ligne, peu lisible sur fond sombre et
impossible à retrouver après un rafraîchissement. Chaque tableau gagne une colonne de 26 px : un
cercle vide au repos, plein et de la couleur d'accent quand la ligne est sélectionnée. Il suit la
sélection réelle — clic, clavier, sélection rétablie — et non un état tenu à part.

**Commits** : `af8133f`, `acef00e`.

### Session 2026-12-11 (soir) et 12 — un secteur en attente, et vingt colonnes

**Un secteur en attente sur un SSD n'est plus une alerte critique.** L'attribut 197, sur un
disque dur, annonce une surface qui se dégrade. Sur un SSD il est souvent absent ou fantaisiste,
et une coupure de courant suffit à marquer en attente les secteurs en cours d'écriture — le cas du
MX500 d'un portable Dell, qui en donnait un au démarrage après un arrêt brutal. Le disque est
désormais reconnu comme SSD de deux façons — `rotation_rate` à zéro chez smartctl, et le type
`nvme` — et l'état passe en `Warning` si SMART est `PASSED` et qu'aucun secteur n'a été réalloué.
Le rouge reste pour un SMART en échec, un secteur réalloué, ou un disque dur.

Au passage, une leçon déjà écrite dans ce TODO et pourtant répétée : mon édition avait réencodé
deux fichiers Windows-1252 en UTF-8, remplaçant 43 caractères accentués par `U+FFFD`. Restaurés
depuis Git, puis édités en latin1, octet par octet. Le contrôle qui l'a révélé — compter les
`U+FFFD` — mérite d'être systématique.

**Les colonnes des alertes ignorées se redimensionnent.** Vingt colonnes pour 2 045 px de largeurs
minimales dans une fenêtre de 1 465 : WPF n'avait rien à répartir, écrasait tout à la largeur
minimum, et aucun élargissement ne pouvait se voir. Le journal de diagnostic l'a dit sans
ambiguïté — « demandée = 130, obtenue = 80 ».

La colonne « Chemin » était la seule en largeur étoile, donc la seule à demander cet ajustement :
elle passe à 240 px fixes, et le tableau est encadré dans son propre défilement horizontal. Il
garde sa largeur naturelle, en-têtes compris, sans toucher aux autres tableaux de l'onglet.

Deux fausses pistes avant celle-là : un style d'en-tête déplacé sans raison, et un défilement
horizontal activé sur tout l'onglet, qui a cassé le tableau de l'historique. Christophe avait
donné la solution dès le premier message : élargir la boîte plutôt que forcer le contenu à y tenir.

**Commits** : `8c4dde0`, `7eb7f60`.

### Session 2026-12-10 et 11 — NetMonitor : blocages, réinitialisation, règles d'IP

**Une tempête dans le journal.** Une IP d'une plage critique ne peut pas être bloquée : chaque
paquet d'un scan relançait pourtant la tentative, et deux lignes partaient à chaque fois. Un seul
scan a produit des centaines de lignes en une seconde. Un **anti-rebond de dix minutes** met
désormais l'IP en quarantaine après un refus : plus de tentative, plus d'alerte, plus de ligne.
Le drapeau est lu **avant** la tentative, sinon le premier événement — celui qu'on veut garder —
disparaissait aussi.

**Un bouton de réinitialisation complète**, troisième de la zone rouge. Deux confirmations : la
première énumère ce qui sera effacé, la seconde demande « Êtes-vous certain ? ». Côté service, la
libération du pare-feu passe en premier — une fois les fichiers supprimés, plus rien ne dirait
quelles règles retirer — puis les historiques, les fichiers d'état, et les réglages.

Trois défauts trouvés au premier essai, tous corrigés :

- le fichier de réglages n'était pas remis à zéro : `Reload()` n'applique que les clés **présentes**
  dans le fichier, donc le supprimer ne changeait rien, et `Save()` réécrivait les anciennes
  valeurs. `RestaurerDefauts()` écrit un fichier d'usine puis le relit champ par champ ;
- le service ne redémarrait pas : l'interface est déclarée `asInvoker`, et `schtasks /Run` sur une
  tâche SYSTEM lui est refusé — l'erreur était avalée. Le service se relance **lui-même**, par un
  `cmd` qui patiente trois secondes : le mutex d'instance unique n'est rendu qu'à la sortie ;
- l'interface n'arrête plus rien : elle attend que le service réponde, jusqu'à trente secondes.

**Deux choses épargnées** par la réinitialisation : les trois caches de plages (Microsoft, Google,
Amazon) — des listes téléchargées, pas un état — et `trusted_devices.json`, qui appartient au serveur
web.

**Les règles d'IP, remises d'aplomb.** « Microsoft like » veut dire « qui ressemble à Microsoft » :

- dans la liste officielle → `Safe`, le trafic passe, l'affaire est classée ;
- ressemblant mais absent → `Critical`, rouge, `[À VÉRIFIER]`, **jamais bloqué** (couper un bloc
  Microsoft emporterait Windows Update) ;
- idem pour Google, **mais bloqué** : Google Cloud héberge quantité de machines d'attaquants, et
  couper une adresse Google ne casse rien ici.

**Le réglage « Bloquer les robots officiels » ne marchait pas.** Les plages Google figuraient dans la
liste des IP critiques, celle qui interdit tout blocage : la case ne pouvait rien produire. Elles en
sont sorties, et le drapeau `Bot` — calculé deux fois, puis jeté par la branche qui l'interceptait —
apparaît enfin dans le tableau.

**Une inversion à ne pas refaire.** Les deux branches ont d'abord été écrites à l'envers : les IP
douteuses blanchies en `Safe`, les vraies Microsoft en rouge. Rien n'a été poussé ni compilé, mais
la leçon reste : sur une règle de sécurité, reformuler ce qu'on a compris avant d'écrire.

**Retouches d'interface** : la colonne des ports de l'onglet HTTPS débordait de douze pixels sur
l'adresse publiée (90 → 112) ; « Enregistrer les réglages » passe à droite, loin du rouge ; et
fermer NetMonitor avec des réglages modifiés demande désormais confirmation, par les événements
routés de WPF plutôt qu'un branchement par champ.

**RomMonitor Tray** : l'avertissement affichait `romok.png`, la disquette saine, faute d'avoir
embarqué `hdd-warning.png` — présent dans les ressources communes mais jamais copié dans le projet.
Corrigé, avec un premier contrôle de sévérité dès le démarrage.

**Les sous-domaines ne sont plus référençables.** Chaque site publié porte l'en-tête
`X-Robots-Tag: noindex, nofollow, noarchive`, et sert un `robots.txt` qui interdit tout. Les deux
se complètent : l'en-tête vaut pour chaque réponse, y compris les robots qui ne lisent pas le
fichier ; le fichier est lu d'abord par ceux qui le respectent. Syntaxe vérifiée avec le Caddy
installé (2.11.9), `reverse_proxy` en place.

**Une machine peut enfin quitter la liste.** Elle ne le pouvait pas : décocher tous ses modules
faisait refuser l'enregistrement, vider son adresse aussi. La liste ne pouvait donc que s'allonger,
et les noms des machines retirées restaient dans la zone — ils pointent toujours vers l'IP, mais la
passerelle ne les sert plus, d'où une erreur de certificat chez qui tombe dessus.

Un bouton **« Supprimer cette machine »** clôt chaque bloc. À l'enregistrement, une machine
disparue déclenche une proposition : ses noms sont déduits de son nom — `préfixe-machine` — donc
on sait exactement lesquels lui appartenaient, et aucun autre enregistrement de la zone n'est
concerné. Un nom déjà absent est ignoré.

**Commits** : `17a4fec`, `3f7c62b`, `7e62696`, `96497ad`, `f0271a6`, `bca54cf`, `6dc365b`,
`269e89c`, `dec5f8e`, `6b98887`, `ef43901`, `f95f813`, `c4dd91f`.

### Session 2026-12-09 (soir) — le texte se détache du fond animé

Le champ de points passait sous les paragraphes. La colonne de texte reçoit un **panneau
translucide** avec flou d'arrière-plan : le fond est adouci derrière elle, et seulement derrière
elle.

Le réglage s'est fait par touches, chaque essai repoussé : 0,55 d'opacité, puis 0,38, 0,22, 0,05,
et finalement **aucun fond** — seuls le flou et une ombre sous les lettres tenaient le contraste.
Le bandeau suivit le même chemin jusqu'au halo : `blur(12px) brightness(1.3)`, assez de flou pour
fondre les points, assez de luminosité pour que la lueur ne s'éteigne pas.

Deux constats utiles : flouter davantage **assombrit** au lieu d'éclairer, et `brightness()` est le
seul levier qui ravive ce que le flou a étalé.

**Commits** : `4ca6fe2`, `1ef6583`, `d358889`, `bad6e7f`, `f54c0e1`, `0abb28b`, `8d040f2`,
`9230abf`, `c69cf9f`, `58d1c70`, `86a2ce6`, `4ce69a2`, `00efa77`.

### Session 2026-12-09 — HTTPS forcé, DNS immédiat, ports occupés

**Le site n'accepte plus le HTTP.** La case « Enforce HTTPS » s'était décochée lors de la
revérification DNS qu'a déclenchée l'ajout du `www`. Une fois recochée, l'apex est resté en
`200` quelques minutes : ce n'était pas un défaut de réglage, mais une copie en cache du CDN de
GitHub (`Age: 489`, `max-age=600`). À l'expiration, le `301` est apparu de lui-même.

**Un nouveau PC sur le réseau : `netmonitor-w11-cuisine`.** Le site était publié, mais son nom ne
se résolvait pas depuis le réseau local — la Livebox retenait qu'il n'existait pas. Huit minutes de
cache négatif, vingt-quatre heures de condamnation.

**La cause de fond : deux horloges désaccordées.** Le site était publié dans la seconde par
`GenerateurCaddyfile`, mais son enregistrement A n'était créé que par la tâche `MCEMonitor_Ddns`,
toutes les quinze minutes. Entre les deux, le nom n'existait pas — et c'est précisément dans cette
fenêtre que le routeur apprend qu'il n'existe pas. La mise à jour DNS est désormais appelée juste
après la régénération du Caddyfile, dans les deux chemins qui publient un nom : l'onglet HTTPS et la
fenêtre « Autres serveurs ». Une boîte dit ce qui a été créé, et se tait quand tout était déjà à jour.

**Le port d'une page web est vérifié avant d'être appliqué**, dans les quatre interfaces de modules.
Chacune tente de s'attacher au port demandé : Windows refuse si un programme l'occupe. Plutôt qu'un
refus sec, elle balaie sa plage — 11000, 12000, 13000, 14000 suivis de cinquante ports — et propose
le premier libre, avec confirmation. Le port déjà appliqué est écarté du balayage, sans quoi le
module se verrait lui-même comme un intrus.

**Commits** : `d46ab61`, `d3b696e`.

### Session 2026-12-08 (soir) — le site passe au téléphone, le fond prend du relief

**Une version pour téléphone.** La balise `viewport` manquait : un mobile affichait la page comme
un écran de 980 px, puis la dézoomatit, d'où un texte de six points. Sous 700 px, les tailles
suivent — titre 30 au lieu de 46, bandeau 30 au lieu de 60, marges divisées par deux, menu qui passe
à la ligne. Le tableau de « Premiers pas » défile dans son propre cadre, avec une largeur minimale :
sans elle, les colonnes s'écrasaient à soixante pixels.

**Le champ de points, densifié puis maillé.** L'écart passe de 22 à 11 pixels — dix-sept mille points
sur un écran 1920, contre huit mille — pour 3,4 ms par image. Chaque point est ensuite relié à ses
voisins de droite et du dessous : la grille se déforme avec la vague et les crêtes deviennent des
plis. Les trente-quatre mille segments partent dans **un seul tracé** ; trait par trait, le même
maillage aurait coûté plusieurs dizaines de millisecondes. Les positions sont calculées une fois par
image dans des tableaux typés, partagés par les points et le maillage.

**Commits** : `ae32ef4`, `0b92109`, `6f57447`.

### Session 2026-12-07 (soir) — le site prend son visage

Le site existe, mais il parle du code et montre des captures d un autre temps. La soirée le
ramène au produit, en gardant sa structure — page unique, fragments, viewer d images.

**L accueil présente, la documentation explique.** Plus aucun module sur l accueil : un texte de
bienvenue dit ce qu est MCEMonitor, ce qu il fait et les trois principes qui tiennent l ensemble. Les
modules vivent dans « Documentation », qui gagne une section « Les clients » : Client Windows et
Client Android ont enfin leur sujet, entre StopMonitor et les journaux.

**La documentation se lit comme une suite.** Chaque sujet porte le précédent et le suivant, en haut
et en bas, avec leur titre. L ordre est défini une seule fois dans le routeur, pas recopié dans
treize fichiers. Le lien « ← Documentation » a disparu : le menu du haut suffit.

**Les captures sont refaites.** Dix pages du central, les quatre interfaces de modules, la fenêtre de
niveaux du Tray, les deux clients. Les zones sensibles sont **floutées** plutôt que couvertes d un
aplat : login du client Windows et de MediaMonitor, chemins et IP publique dans NetMonitor. La barre
d état du téléphone a été retirée, l opérateur et l heure n apprenant rien.

**Un fond animé.** Un canevas fixe dessine une grille de points bleus dont la position suit trois
sinus : la vague se creuse, les points se tassent en bandes et se touchent aux crêtes. Rien n est
précalculé, tout est recalculé à chaque image. Le dessin s arrête quand l onglet est caché, et
« mouvement réduit » fige une image.

**L icône de l onglet**, vectorielle, avec ses deux PNG frères dessinés par le même code.

**Trois pièges de cache, tous corrigés à la source** : la feuille de style (numéro de version), les
fragments chargés par `fetch` (horodatage), et les images remplacées sous le même nom (`?v=2`).
Le troisième cas aurait laissé l ancienne capture de MediaMonitor en place.

**La publication était bloquée** par un « DNS Check in Progress » : GitHub vérifie l apex **et** le
`www` dès qu un domaine est déclaré. L enregistrement manquait ; posé, la publication est repartie
dans la minute.

**Commits** : `9d8f586`, `be38e33`, `64f3709`, `fe0fc99`, `4c3a4bb`, `2748285`, `64621ae`,
`040abc4`, `1fdd97d`, `b70aca3`, `6154e3f`, `c451c66`, `77e3fe2`, `d734a64`, `d8504cf`.

### Session 2026-12-07 — le site prend corps, et le DMARC se voit enfin

**Le README refait autour du produit.** Il s ouvre sur ce qu est MCEMonitor — le poste de commande
d un Media Center, au-dessus de modules autonomes — puis suit les dix pages de l interface, de
`Email` à `À propos`. Les sections qui décrivaient le code plutôt que le produit ont disparu, leurs
décisions structurantes remontées dans l introduction.

**Le site passe sur son nom de domaine.** `docs/CNAME` déclare `mcemonitor.org`, quatre A et quatre
AAAA pointent vers GitHub Pages, le certificat Let's Encrypt est émis par GitHub — le wildcard de la
passerelle ne couvre pas l apex, et n a donc rien à voir ici. `www` est volontairement absent :
Christophe n en veut pas.

**Le DMARC ouvre les yeux.** Ajout d un `rua` par l interface Infomaniak, qui présente un formulaire
par champ plutôt qu un texte brut. Au passage, une fausse alerte tombe : le DKIM existait déjà, avec
le sélecteur daté `20261127` — il avait été cherché sous `mcemonitor._domainkey`, un nom qui n a
jamais existé. Leçon : un sélecteur DKIM n est pas le nom du domaine.

**Le site gagne des sujets.** Chaque encadré pointe vers `#sujet/<nom>`, le routeur va chercher
`pages/sujets/<nom>.html`. Onze sujets écrits à partir du README, dont les trois modules qui
manquaient : RomMonitor, SystemMonitor et NetMonitor. Défaut corrigé au passage : le routeur ne
prenait que le premier bloc `.features`, donc la documentation n affichait que quatre cartes sur
douze.

**Les captures refaites en WPF.** Dix pages de l application, une par onglet, puis les quatre
interfaces de modules. Les adresses de la page Email sont masquées, ainsi que les chemins et l IP
publique de la maison dans NetMonitor. Les deux anciennes captures de MediaMonitor ont servi, leurs
champs de connexion masqués.

**Deux pièges de cache, tous deux corrigés à la source.** La feuille de style d abord : sans numéro
de version, le navigateur gardait l ancienne, et les encadrés cliquables redevenaient de simples
liens bleus. Les fragments ensuite : chargés par `fetch`, ils gardaient la version précédente et les
captures ajoutées n apparaissaient jamais. Un horodatage sur chaque fragment règle le cas pour de
bon.

**La mise en page.** Titre en gras, filet, puis texte dans chaque encadré ; flèches retirées ; quatre
encadrés par ligne au-delà de 860 px, avec un conteneur élargi à 1420 px — la grille seule comprimait
les cartes à 205 px.

**Commits** : `ec45746`, `468122c`, `9b1b8c0`, `b50167f`, `b7de1ac`, `54bd415`, `2c0fea1`,
`3fd44ad`, `5f53dab`, `3906213`, `1164e40`, `59dfad5`, `86a5e64`, `8183b6b`, `eb36b16`,
`aedf883`.

### Session 2026-12-04 — statistiques d agressivité, et version estampillée

**Le classement par organisation.** Une IP isolée ne dit pas grand-chose ; une organisation qui revient
avec cent adresses dit beaucoup sur la qualité de son hébergement. Trois axes mesurables avec les
données déjà en place, chacun ramené à une échelle 0-1 par le maximum observé : le **volume** (IP
distinctes), l **insistance** (tentatives après blocage) et la **diversité** (pays). Score sur 100,
pondéré 40/40/20.

Sur les données réelles, Google LLC sort premier — 99 IP, 884 tentatives — suivi de « Private Customer »,
étiquette générique d un hébergeur, 112 IP et 694 tentatives. À l inverse, Infrawatch a 66 IP mais
13 tentatives seulement : il a frappé une fois et n est pas revenu, et le score le place bas, à juste
titre.

**Les scanners d Internet sont signalés, pas écartés.** Censys, Palo Alto, Shadowserver et ONYPHE
totalisent 269 IP et domineraient tout classement. Ils sont marqués, et masqués par défaut — une case
permet de les réinclure.

**Le filtre se fait sur l organisation, pas sur l origine.** Ces services sont enregistrés avec
`isKnownScanner=false` et `origin=Blacklist` : un filtre par origine ne les aurait pas vus. La
comparaison porte donc sur `org` et `isp`.

**Un défaut trouvé en simulant le calcul** avant d installer : « palo alto networks » ne contient pas
« paloalto » tel quel, et Palo Alto passait au travers du filtre. Les espaces sont maintenant retirés
avant comparaison.

**Deux rendus, un même classement.** La page web affiche douze organisations en barres horizontales,
avec infobulle donnant IP, tentatives et pays ; l interface WPF ajoute une quatrième ligne à son
panneau de statistiques. Plusieurs allers-retours ont été nécessaires pour qu ils se ressemblent :

- la page en montrait vingt, l interface douze — les deux listes ne se superposaient pas
- Chart.js masquait des noms quand les barres étaient serrées : la carte prend toute la largeur et
  `autoSkip` est désactivé
- LiveCharts faisait de même, un nom sur deux : `MinStep = 1` et `ForceStepToMin`. Corrigé aussi sur
  les deux graphiques « Top 10 », qui souffraient du même défaut
- l épaisseur des barres est calée sur celle des Top 10 — 24 px dans l interface, 22 px sur la page —
  et les extrémités sont arrondies

**Les statistiques globales comptaient trop peu.** La page annonçait 454 alertes et 360 IP alors que
1 119 adresses sont bloquées : le bloc global se calculait sur l historique des alertes, plafonné à
500 entrées. Les deux sources sont désormais réunies, dédoublonnées par IP ; le pays d une IP bloquée
est lu dans le fichier quand le cache GeoIP ne la connaît pas encore.

**Le rafraîchissement des statistiques se met en pause.** La page était rechargée toutes les soixante
secondes par une balise `meta refresh`, ce qui effaçait la granularité choisie et la case des
scanners. Le rechargement passe en JavaScript et s arrête dès qu un filtre agit ; la barre d actions
dit lequel des deux modes est en cours. Un bloc d initialisation du graphique de période, écrit deux
fois, a été supprimé au passage.

**La version estampillée dans tous les projets.** Seuls MCEMonitor.UI, MCEMonitorClient et le projet
Android dépendaient de GitVersion : les quatre modules, leurs Tray et leurs interfaces, WakeMonitor,
StopMonitor, MCEMonitor.Languages et MCEMonitorClient.Shared s annonçaient tous `1.0.0`, quel que soit
le commit. Les dix-huit projets livrés sont désormais estampillés.

**Une fenêtre de niveaux sur le bureau.** Le Tray de SystemMonitor gagne deux entrées de menu :
« Afficher les niveaux » et « Toujours visible ». La première ouvre une petite fenêtre sans bordure au
coin inférieur droit, au-dessus de la barre des tâches, avec huit cadrans — CPU, CPU °C, GPU, GPU °C,
VRAM, RAM, débit descendant et montant.

- chaque cadran est un arc de 240° avec aiguille, la valeur sous le cadran plutôt que dedans :
  l aiguille traversait le chiffre dès qu elle pointait vers le bas
- arc et chiffre prennent la couleur de la charge : vert jusqu à 50 %, ambre jusqu à 80, rouge au-delà
- une mesure absente — température sans PawnIO, GPU sans carte dédiée — donne un cadran gris et « — » :
  on voit que la mesure manque, pas qu il n y a pas de capteur
- le réseau dispose d une échelle à 250 Mo/s, soit 2 Gbit/s, et d une couleur bleue fixe : sur une
  ligne fibre, une aiguille au maximum ne signale pas une alerte mais une ligne qui travaille. Le
  code couleur vert/ambre/rouge reste aux quatre cadrans de charge, où il a un sens
- le bord bas reste fixe, donc la fenêtre grandit vers le haut si l on ajoute une ligne
- coins arrondis par une région à quatre arcs, contour gris soutenu

**Le facteur 1024, dormant depuis l origine.** Le cadran réseau annonçait 23 000 Mo/s pendant un
téléchargement à 22 Mo/s. Le capteur Throughput de LibreHardwareMonitor rend des **octets par
seconde**, pas des kilo-octets, malgré le nom `DownloadKBps` du champ — vérifié en comparant, dans le
même processus, les octets réellement reçus par la carte et la valeur du capteur : ratio 1,00. Le même
facteur faussait trois autres affichages : la page web du service, la fenêtre WPF et le client
Android, tous en « 1024 fois trop gros ». Les quatre passent maintenant par une mise en forme commune
— Mo/s au-delà du mégaoctet, Ko/s en dessous, pour qu un débit à 170 Ko/s ne devienne pas « 0,0 Mo/s ».
Leçon : un débit « énorme » ne surprend personne sur une page de statistiques, et le nom d un champ
n est pas une preuve de son unité.

**Quatre défauts corrigés à l exécution**, tous invisibles à la compilation :

- un fond transparent affecté sans en avoir le style levait une exception dans le constructeur de la
  fenêtre, avant même son `Show()` — d où une coche qui ne montrait rien et un Tray tué ;
- le déplacement calculé en delta relatif à une fenêtre qui bouge donnait un effet d aimant, chaque
  mouvement s ajoutant au précédent ;
- ce même déplacement ne captait le relâchement que si le curseur se trouvait encore sur la fenêtre :
  pendant un geste vif elle a du retard, le curseur en sort, `MouseUp` n arrive jamais et la fenêtre
  reste collée à la souris. Le geste est désormais confié à Windows (`ReleaseCapture` puis
  `WM_NCLBUTTONDOWN`/`HTCAPTION`), qui capture la souris au niveau système ;
- GDI+ renvoyait « Out of memory » sur l arc de valeur après un moment, sans que la mémoire manque :
  handles GDI stables sur 600 peintures, aucune taille de contrôle ni valeur aberrante ne le casse.
  C est le symptôme d une surface devenue inutilisable — écran éteint, session verrouillée. Le tracé
  est isolé sous protection : un cadre raté coûte un rafraîchissement, pas le Tray. Un journal
  plafonné à 256 Ko note l incident dans `%LOCALAPPDATA%\MCEMonitor\SystemMonitorTray.log`.

**Tag v3.5.4 posé, sans release** : décision de Christophe, qui attend que tous ses postes utilisent
le nom de domaine.

**Commits** : `9a3b6ca` (barre de défilement), `0930630` (statistiques globales), `c1efbd8`
(classement), `b24229b`, `b216a30`, `df2e70d`, `564d878`, `78daa4e`, `4699941`, `9372be7`,
`fa019ab` (rendus), `49c3bac` (rafraîchissement en pause), `aff9c07` (doublon), `f65eed4`
(estampillage), `eecd5f2` (fenêtre des niveaux), `84f1cc6`, `d5d51b7` (échelle et couleur réseau),
`92e9e65` (octets par seconde), `8d930ff` (Mo/s partout), `a455dcc` (textes rapprochés),
`44bf2cd` (peinture protégée), `7c07f4f` (déplacement confié à Windows).

### Session 2026-12-03 — TvTitleParser : deux formats de guides, et passage en UTF-8

Le guide DVBViewer a change de forme, et l ancienne n a pas disparu : les deux cohabitent selon la
chaine. Le parseur n en connaissait qu une.

**Ancien format**, toujours en service sur TF1 et consorts :

    Esprits criminels - Saison 6 / Episode 1 (2/2) : Plus sombre qu...

**Nouveau format**, sur TMC, France 5, Gulli, L Équipe :

    Esprits criminels (Le rouge et le noir) S7 (13/24)
    Un dîner presque parfait ║ Emission du 01 déc. 2026

Aucune règle ne reconnaissait le second : il tombait dans le nettoyage, qui transformait chaque
parenthèse en virgule. Résultat, « Esprits criminels , Le rouge et le noir, S7 , 13, 24 », avec
saison et épisode à zéro.

**Cinq règles, désormais.** `Saison X / Episode Y` ; `Série (Titre) S7 (13/24)` avec le total
ignoré ; `Série - Épisode` découpé sur le **dernier** tiret, pour que « NCIS : Los Angeles - Guerre
personnelle » garde son nom entier — la règle précédente y voyait un séparateur et rendait « NCIS » ;
`Série : Épisode` ou `Série ║ Épisode` ; et le titre conservé tel quel pour le reste.

**Le nettoyage ne remplace plus rien.** Tout caractère absent d une liste blanche devenait « , » :
« 100% Mabrouk » donnait « 100, Mabrouk », « 6/7 LE MORNING RMC » donnait « 6, 7 LE MORNING RMC ».
Cette conversion datait du temps où les tirets servaient de séparateur, ce que la règle du tiret
traite maintenant.

**La description de DVBViewer trompait tout.** Le titre reçu n est pas celui du guide : DVBViewer y
colle une description après un tiret, dont les éléments sont séparés par des virgules.

    N oubliez pas les paroles ║ Jeu - Jeu, N oubliez pas les paroles Saison 0, France, Australie, 0+

La règle du tiret prenait cette description pour un nom d épisode, et la double barre n avait plus
rien à découper. Elle est retirée avant analyse, sur un critère simple : ce qui suit le dernier tiret
contient une virgule. Un nom d épisode en contient rarement une.

**Deux pièges d encodage, notés pour ne pas les refaire.** Ce fichier était en Windows-1252, où la
double barre (U+2551) n existe pas : écrite telle quelle, elle devenait un « Q » dans un commentaire.
Et une apostrophe typographique, écrite en latin1, devenait un caractère de contrôle invisible. Dans
ces fichiers, tout caractère hors Windows-1252 doit s écrire en échappement C#.

**Une trace dans le journal.** Savoir ce que le parseur avait compris demandait d interroger l API :
une ligne `[PARSE] brut=[...] -> nom=[...] S=.. E=.. serie=[..] ep=[..]` accompagne désormais chaque
enregistrement. Elle s écrivait d abord à chaque cycle — douze lignes par minute — et ne s écrit plus
qu au changement de titre.

**MédiaMonitor passe en UTF-8 avec BOM** : 27 fichiers texte (Core, Service, Tray, UI), les deux
fichiers du parseur, et `InfoPopupWindow.xaml`, seul XAML qui n en avait pas. Les trois icônes,
apparues dans l inventaire parce qu un binaire n est jamais de l UTF-8 valide, ont été écartées —
vérifié : en-tête ICO intact.

**Une faute de jugement, notée aussi.** J ai d abord lancé la conversion des 122 fichiers non UTF-8
de tout le dépôt, en pleine mise au point du parseur. Christophe m a arrêté. C était réversible et
vérifié, mais cela mélangeait deux chantiers : une régression n aurait plus été attribuable. La
conversion globale reste dans « À faire », à faire à froid, projet par projet.

**Commits** : `1a15282` (nouveau format), `cd117a1` (double barre), `4952c70` (description),
`ff1a852` et `1666ec1` (trace, puis trace unique), `e3be353`, `3099cdc`, `e0293b5` (UTF-8).

### Session 2026-12-01 (soir) — client Android : tri par état, bouton « En savoir plus »

Deux demandes d usage, sur le client mobile.

**La liste des serveurs suit maintenant leur état** : en défaut d abord, Critical avant Warning, puis
ceux qui répondent, puis les injoignables, les désactivés fermant la marche. À nom égal, l ordre
alphabétique tranche. La liste n est reconstruite que si l ordre change vraiment : sans cette
précaution, elle aurait été remaniée toutes les deux secondes par le rafraîchissement des couleurs.

**Un bouton « En savoir plus »** ouvre la page web du service dans le navigateur du téléphone. Il ne
demande aucune adresse supplémentaire : il reprend celle que le client interroge déjà, par une
propriété calculée `WebUrl` qui omet le port quand c est celui du schéma — 443 en HTTPS, 80 en HTTP.
Corriger l adresse du serveur corrige donc les deux.

À noter : le manifeste Android autorise le trafic en clair (`usesCleartextTraffic="true"`), donc HTTP
fonctionne encore en local. Depuis l extérieur, seuls les noms en HTTPS répondent, les ports HTTP de la
box étant fermés.

**Commits** : `f722895` (tri et bouton), `7ad5cf9` (Critical avant Warning).

### Session 2026-12-01 — NetMonitor : Ignorer, plages Amazon, OTP derrière Caddy

Une journée de retours d usage sur le module réseau, chacun trouvé à l écran plutôt qu en théorie.

**L OTP était contourné en HTTPS.** La faille la plus sérieuse de la journée. Caddy se connecte
au module depuis 127.0.0.1, et `IsLocalRequest` y voyait une requête locale : une session était
créée sans code. N importe qui connaissant l URL entrait avec le seul mot de passe, alors que
l interface annonçait un OTP. Le module lit désormais `X-Forwarded-For` — mais uniquement si la
connexion vient du proxy local, sinon un poste du réseau pourrait le forger pour se faire passer
pour lui.

**Le bouton « Safe ? » était invisible en thème clair.** Il posait deux fois son `Foreground` :
la ressource du thème, puis `White` en dur, qui l écrasait. Or `BoutonVertFond` vaut blanc en
thème clair — blanc sur blanc. Le setter en dur a disparu ; le thème décide, comme partout
ailleurs.

**Les plages Amazon.** Les plages « Microsoft-like » incluent `52.0.0.0/8`, où Amazon possède
aussi des adresses : toute connexion vers EC2 était marquée « à vérifier ». `AwsIpRangeService`
télécharge la liste officielle (près de 18 000 préfixes), la met en cache et la rafraîchit. Une
IP Microsoft-like qui appartient à Amazon ne marque plus rien : les détecteurs suivants jugent
normalement. La classer Safe aurait créé un angle mort.

Les trois listes ont désormais leur entrée dans « Listes officielles » — coche et délai propres,
y compris pour Amazon qui suivait celles de Microsoft. Et un bouton « Éditer l URL » par liste,
avec une fenêtre adaptée : un champ pour Microsoft et Amazon, trois pour Google. Celle de
Microsoft reste **vide** par défaut, le fichier publié portant la date du jour ; l interface
l explique plutôt que de laisser croire à un oubli.

**La colonne Processus.** Une alerte sortante ne disait pas qui parlait, alors que le service
capturait le PID et le chemin. Ajoutée sur la page web, puis dans l interface — avec le chemin
complet en infobulle.

**Le bouton Ignorer.** Une alerte sans suite encombrait le tableau : bloquer était
disproportionné, marquer Safe était faux. « Ignorer » retire la ligne, sans règle de pare-feu ni
whitelist ; si l intrusion se reproduit, elle revient. Sur la page web, un « × » discret à côté
du bouton Safe ?.

**Deux effacements qui ne tenaient pas au redémarrage.** « Actives » n est pas un état mais une
durée : `LoadHistory` reconstruit la liste depuis l historique, pour tout ce qui a moins de 24 h.
Vider la mémoire ne changeait donc rien au fichier, et les lignes revenaient. Ignore et Vider
retirent maintenant de l historique, et appellent `SaveHistory`. L audit, fichier distinct,
n est pas touché.

**« Le service n a pas répondu ».** Le client abandonnait au bout de trois secondes
(`GLOBAL_TIMEOUT_MS`), alors que la réévaluation des blocages en prend quatre : il fermait le
tuyau, et le service recevait « Pipe is broken » en écrivant sa réponse. Un délai de deux minutes
s applique désormais aux commandes qui travaillent vraiment — réévaluation, analyse forcée,
blocage, déblocage, whitelist de processus.

**Le pare-feu reconstruit à chaque geste.** `DeleteAllBlockRules` listait les règles via
`Get-NetFirewallRule`, puis les supprimait une par une avec netsh : huit secondes pour retirer
une adresse, cinquante pour six. `Remove-NetFirewallRule` fait les deux d un coup. La sortie
standard n est plus redirigée au passage : elle n était pas lue, et un tampon plein aurait figé
le processus.

**Deux erreurs de ma part, notées pour ne pas les refaire.** La fenêtre d édition d URL avait été
créée dans `MCEMonitor.UI` : les modules sont indépendants, elle ne compilait pas. Et elle
utilisait `BoutonSecondaire`, style de MCEMonitor.UI absent du module — un `StaticResource`
manquant n est pas vu par le compilateur, il fait planter la fenêtre au chargement. Vérifier
`x:Key=` dans les thèmes du module avant d écrire un `StaticResource`.

**Commits** : `4a12487` (Safe ? et OTP), `50099df` (colonne web), `d0f0799` (plages Amazon),
`321b022` (réglages AWS), `30520ce` (URL éditables), `2b56256` (champ Microsoft vide),
`332c9e2` (Ignorer), `2b6d12b` (délais IPC), `080e9fb` (pare-feu), `893e80d` (colonne UI),
`276c7df` (persistance).
