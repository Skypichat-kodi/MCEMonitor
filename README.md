# MCEMonitor

**Le central de supervision d'un Media Center.** Windows, C# / .NET 8. Licence MIT.

MCEMonitor est une application Windows unique qui réunit, dans une seule fenêtre, tous les
contrôleurs d'une installation média : le matériel, les disques, les lectures en cours, le
réseau, les réveils et les arrêts de la machine. Chaque domaine est un **module autonome** —
un service, une interface, une icône de notification et une page web — et MCEMonitor sert de
poste de commandement : on y règle les seuils, on y active les services, on y configure l'envoi
des alertes et l'accès distant.

Le logiciel ne se contente pas d'afficher des courbes : il **agit**. Il bloque une adresse IP
hostile au pare-feu, coupe la machine à l'heure dite, envoie un rapport avant l'arrêt, publie
les modules en HTTPS sous un nom de domaine, réveille une machine par Wake-on-LAN.

---

## Ce qu'est MCEMonitor, en une image

```
                        ┌──────────────────────────────┐
                        │        MCEMonitor.exe        │
                        │  la fenêtre de pilotage      │
                        │  Email · HTTPS · On/Off      │
                        │  les quatre modules          │
                        └───────────────┬──────────────┘
                                        │  crée les tâches, écrit les réglages
        ┌───────────────┬───────────────┼───────────────┬───────────────┐
        │               │               │               │               │
  ┌─────▼─────┐   ┌─────▼─────┐   ┌─────▼─────┐   ┌─────▼─────┐   ┌────▼─────┐
  │ Media     │   │ Rom       │   │ System    │   │ Net       │   │ Stop /   │
  │ Monitor   │   │ Monitor   │   │ Monitor   │   │ Monitor   │   │ Wake     │
  │ .Service  │   │ .Service  │   │ .Service  │   │ .Service  │   │ .exe     │
  └─────┬─────┘   └─────┬─────┘   └─────┬─────┘   └─────┬─────┘   └────┬─────┘
        │               │               │               │               │
     .UI / .Tray     .UI / .Tray     .UI / .Tray     .UI / .Tray     console
     page web        page web        page web        page web
```

Trois principes tiennent l'ensemble :

- **Modules indépendants.** Aucun module ne dépend d'un autre, ni d'une bibliothèque commune :
  chacun a ses propres copies de styles, ses plages de ports, sa configuration. Un module peut
  vivre seul, être réinstallé seul, tomber seul.
- **Tâches planifiées, pas de service noyau.** Les modules tournent en session 0 par
  `schtasks`, créées par MCEMonitor quand on active le module. La désinstallation reste propre.
- **Chaque module a sa page web.** Un serveur HTTP autonome, dans la plage de ports du module,
  avec authentification, sessions et export PDF. Les clients Windows et Android s'y connectent
  par des routes API.

---

## Les dix pages de l'interface

L'interface se parcourt de gauche à droite ; voici ce que fait chaque page, dans cet ordre.

### Email

Le facteur commun de tous les modules : **sans adresse d'envoi, aucun module ne peut alerter**.

- serveur SMTP, port, adresse d'expédition, mot de passe, destinataire ;
- sécurité de la connexion (STARTTLS sur le port 587, SSL sur le 465) ;
- bouton **Tester Email** qui envoie un message réel et affiche la réponse du serveur.

La configuration est **commune** : un seul fichier `email.config` alimente les alertes de tous
les modules, les rapports avant arrêt et les codes OTP de NetMonitor.

### HTTPS

L'accès distant, celui qui rend les modules joignables depuis n'importe où, sans certificat à
installer sur les appareils.

- un **nom de domaine** et un certificat **wildcard Let's Encrypt**, obtenu par défi DNS : aucun
  port supplémentaire à ouvrir sur la box ;
- **publication module par module** : chaque case cochée crée un site, avec son adresse publiée ;
- **autres machines du réseau** : une fenêtre dédiée les déclare, avec détection automatique —
  le nom par résolution inverse, le type de module par le `realm` annoncé par son `401` ;
- **mise à jour de l'adresse IP publique** toutes les quinze minutes, si elle n'est pas fixe ;
- **passerelle Caddy** pilotée d'ici : démarrer, arrêter, état en direct, port d'écoute.

Une seule machine expose le 443 et porte le certificat ; les autres s'y déclarent, publiées sous
des noms aplatis (`netmonitor-mce-salon.exemple.org`) — le wildcard ne couvrant qu'un seul
niveau.

### On/Off

La programmation des arrêts et des veilles.

- heure et minute, et le type d'action : **arrêt** ou **veille** ;
- enregistrement immédiat dans une tâche planifiée Windows ;
- le démarrage automatique, lui, ne peut pas être commandé par une machine éteinte : c'est le
  rôle du Wake-on-LAN, décrit plus bas dans WakeMonitor.

### MediaMonitor

Ce que le Media Center **joue**, et par qui.

- lectures en cours et historique : films, séries, musique, images, depuis les partages SMB du
  réseau (FFmpeg et TagLib pour lire les métadonnées) ;
- canaux et enregistrements **DVBViewer**, avec un parseur qui démêle les deux formats de
  guides : saison, numéro, nom de série et titre de l'épisode ;
- enrichissement TMDB et Discogs, aperçu de série, filtres et recherche sur la page web ;
- **rapports par email** — manuels, ou automatiques avant l'arrêt de la machine ;
- sauvegardes de l'historique au format JSON, et rapports **PDF A4 paysage**.

La page donne aussi l'activation du service, la périodicité de collecte et le bouton
**Ouvrir MediaMonitor**.

### RomMonitor

L'état des supports : disques durs, SSD, NVMe.

- remplissage de chaque volume, températures et **santé SMART** relevées par `smartctl` ;
- seuils réglables : **danger** et **critique** sur l'espace libre, en pourcentage ;
- **surcharge disque** mesurée en *indice de charge* (lecture et écriture cumulées, avec mesure
  et nombre de relevés consécutifs) plutôt qu'en pourcentage, plus parlant à l'usage ;
- alertes email séparées pour la défaillance SMART et pour la surcharge ;
- journal tenu à jour de chaque problème détecté.

### SystemMonitor

La machine elle-même.

- processeur, mémoire, cartes graphiques, réseau — avec températures via
  **LibreHardwareMonitor** et **PawnIO** ;
- écrans bleus et minidumps, principaux processus consommateurs ;
- seuils d'alerte : CPU, RAM, température CPU, température GPU ;
- page web avec courbes, et une **fenêtre de niveaux** dans la zone de notification : huit
  cadrans posés sur le bureau, mis à jour en continu.

### NetMonitor

Ce qui entre et sort du réseau, et ce qui n'aurait pas dû.

- capture **WinDivert**, géolocalisation des adresses, listes noires (IPsum, plages Amazon) ;
- détection des scans de ports, des connexions sortantes suspectes et du **beaconing** (rappels
  réguliers vers un serveur de commande) ;
- **blocage automatique** par le pare-feu Windows, avec un interrupteur principal et quatre
  niveaux : menaces critiques, menaces inconnues, scanners de recherche, robots d'indexation ;
  les services de confiance restent épargnés ;
- bouton **Ignorer** pour une adresse, et liste blanche de processus ;
- statistiques d'agressivité par organisation, graphiques, export PDF avec carte ;
- accès web protégé par mot de passe, avec **code OTP par email** en option.

### WakeMonitor

Pourquoi la machine s'est-elle réveillée toute seule ?

- cause du dernier réveil, lue dans les événements **Power-Troubleshooter** (ID 1) ;
- email contenant ce que l'on choisit d'y voir : IP publique, IP locale, adresse MAC, USB,
  cause, durée ;
- **Gérer MAC autorisées** : la liste des machines réveillables d'ici, au format
  `AA:BB:CC:DD:EE:FF` ;
- **réveil programmé** : un paquet magique envoyé chaque jour à l'heure choisie à toutes ces
  adresses, à condition que la machine soit allumée à ce moment-là.

### StopMonitor

Pourquoi la machine s'est-elle arrêtée, et quand a-t-elle redémarré ?

- deux tâches installées par l'automatisation : une à l'arrêt, une au démarrage ;
- journalisation des arrêts, des pannes et des coupures, avec leurs causes ;
- envoi d'un email récapitulatif, et bouton de test du courrier.

### À propos

- version de l'application, estampillée à la compilation par **GitVersion** ;
- **dossier des journaux**, avec un bouton pour les purger ;
- changement de **thème** clair ou sombre ;
- licence MIT.

---

## Les briques, derrière chaque module

Chaque module de surveillance est fait de trois exécutables et d'une page web :

```
<Module>.Service.exe   tâche planifiée, session 0
   • collecte (ETW, SMB, SMART, capture réseau…)
   • serveur IPC (named pipe)   ←  <Module>.UI.exe (WPF)
   • serveur web (HttpListener) ←  navigateur, clients Android et Windows
   • envoi email, export PDF
```

- **IPC par named pipe**, jamais par HTTP, entre l'interface et son service ;
- **pages web** servies par un `HttpListener` autonome, sans ASP.NET, relues depuis
  `ProgramData` à chaque démarrage du service ;
- **notifications** : l'icône de notification interroge le service par IPC, affiche une popup
  et joue un son ;
- **plages de ports réservées** : 11000, 12000, 13000, 14000 (+50). Une valeur hors plage,
  venue d'un fichier modifié à la main, est ramenée au défaut et signalée au journal.

### Accès web et sécurité

Chaque page web a son propre fichier `Xxx.web.config` : activation, port, identifiants, et pour
NetMonitor les paramètres OTP.

- sessions de 15 minutes, cookie `HttpOnly` et `SameSite=Strict`, qualifié par le port ;
- « se souvenir de cet appareil » : 30 jours, mémorisé côté service ;
- OTP à six chiffres pour NetMonitor : valable cinq minutes, usage unique, trois tentatives ;
- routes API (`/api/summary`, `/api/detail`, …) en Basic Auth, sans session, pour les clients ;
- actions destructives acceptées **en POST seulement** ; un GET renvoie 404 ;
- pages servies en `no-store` : modifier un template puis redémarrer le service suffit.

---

## Installation et compilation

| | |
|---|---|
| Système | Windows 10, 11 ou Server (x64) |
| Runtime | **.NET 8 Desktop Runtime** |
| RAM | 8 Go minimum (vérifié par l'installeur) |
| Droits | Administrateur (tâches planifiées et règles pare-feu) |
| Optionnel | **PawnIO**, pour les températures CPU et GPU |

```bat
build.bat          :: 21 publications dotnet, tag Git tous les 100 commits, Installeur
BuildAndroid.bat   :: client Android (MAUI)
```

L'installeur Inno Setup propose deux composants : **core** (application, services, interfaces,
icônes de notification) et **client** (client Windows déporté). Il arrête les processus,
supprime les tâches et le pilote WinDivert avant de copier. **Ce n'est pas lui qui crée les
tâches** : MCEMonitor s'en charge quand on active un module.

| Chemin | Contenu |
|---|---|
| `C:\Program Files\MCEMonitor\` | `MCEMonitor.exe`, interfaces WPF, icônes de notification |
| `C:\ProgramData\MCEMonitor\` | services, templates web, langues, outils (`smartctl`, ffmpeg), données GeoIP |
| `C:\ProgramData\MCEMonitor\Logs\` | journaux par module |
| `C:\ProgramData\MCEMonitor\*.config` | configuration de chaque module (clé = valeur, rechargée à chaud) |
| `C:\ProgramData\MCEMonitor\Backups\` | sauvegardes JSON de MediaMonitor |

---

## Arguments de démarrage

`MCEMonitor.exe` lit quelques arguments avant d'ouvrir sa fenêtre. Ceux qui exécutent une
action la font puis se terminent aussitôt, même si l'interface est déjà ouverte — ce sont eux
que lancent les tâches planifiées.

| Argument | Effet |
|---|---|
| `--run-scheduled sleep` · `shutdown` | exécute l'action programmée : veille ou arrêt, à l'heure lue dans `Shutdown.config`, avec annonce par e-mail |
| `--renew-cert` | renouvelle le certificat Let's Encrypt de l'accès distant (lego) |
| `--update-ddns` | met à jour les enregistrements A des noms publiés quand l'IP publique change |
| `--run-gateway` | démarre la passerelle Caddy — tâche `MCEMonitor_Caddy`, au démarrage de la machine |
| `--force-update` | vérifie une mise à jour même si la case est décochée, et propose la dernière publication même quand c'est déjà la version installée — la boîte demande alors « La réinstaller ? ». Pour éprouver la chaîne sans publier un numéro de plus |
| `-lang fr-FR` · `en-GB` (ou `fr` · `en`) | force la langue de l'interface au lieu de celle de Windows |
| `-fr` · `-en` | même chose, sans valeur à donner |

```bat
MCEMonitor.exe --force-update
MCEMonitor.exe -lang en-GB
MCEMonitor.exe -fr
```

---

## Clients Windows et Android

Le **client Windows** interroge les serveurs déclarés et affiche leurs notifications ; il
s'installe indépendamment du reste, avec ses trois briques `Config`, `Service` et `Tray`.

Le **client Android** (MAUI) fait de même sur mobile, en lecture seule sur les routes API :
liste des serveurs triée par état, pages de détail, bouton « En savoir plus » vers la page web.

Les deux partagent le **même format d'export JSON** (identifiants en clair), ce qui permet de
transférer les serveurs d'un appareil à l'autre. Le format `.config` propre à Windows reste
disponible, avec son mot de passe chiffré en DPAPI — donc illisible ailleurs.

---

## Langues

Quatre fichiers dans `MCEMonitor.Languages\Languages\` : `fr-FR.json`, `en-GB.json`,
`de-DE.json`, `es-ES.json`. Les deux derniers sont volontairement vides à ce stade.

Trois syntaxes coexistent, une par domaine : `{{tr:clé}}` dans les pages HTML,
`LanguageManager.Get("clé")` en C#, `{loc:Tr 'clé'}` en XAML. Les clés sont des **phrases
françaises** : à défaut de traduction, la clé s'affiche, et le français reste lisible.

---

## Dépannage

| Symptôme | Piste |
|---|---|
| Un module ne démarre pas | `schtasks /Query /TN "MCEMonitor_<Module>Service"` |
| Page web inaccessible | `WebEnabled` et `WebPort` dans `Xxx.web.config`, et la règle pare-feu du port |
| Page web figée après un build | `Ctrl+F5`, puis redémarrer le service |
| Capture réseau inactive | Pilote WinDivert bloqué (antivirus) : voir `NetMonitor.Service.log` |
| Températures absentes | PawnIO non installé |
| Données GeoIP absentes 24 h | Quota de l'API atteint, reprise automatique (`[GEOIP] Quota épuisé`) |
| Page HTTPS en 502 | La passerelle répond, le module est muet : service arrêté ou serveur web désactivé |
| `ERR_CERT_AUTHORITY_INVALID` | Un autre serveur occupe le 443 : `netstat -ano \| findstr ":443"` |
| Nom publié introuvable depuis le LAN | Cache négatif du routeur : comparer `nslookup <nom> 8.8.8.8` |
| Un nom publié répond **200 sans un octet** | Caddy ne connaît pas ce site : coche et **enregistre** dans HTTPS → Autres serveurs |

---

## État du projet

- Versionnement `vX.Y.Z`, tag automatique par GitVersion. Chaque série mineure marque un grand
  changement : **2.x** WinForms, **3.0.x** WPF, **3.5.x** HTTPS.
- Dernière version publiée : **3.5.2**, l'accès distant HTTPS.
- Suivi des travaux : `TODO.md`. Site du projet : <https://mcemonitor.org>

## Licence

**MIT** — voir `LICENSE`. Le script d'installation Inno Setup est couvert séparément par
`LICENSE_inno.txt`.
