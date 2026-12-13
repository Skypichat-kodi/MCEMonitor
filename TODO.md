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


- [ ] **Supprimer les orphelins antérieurs au mécanisme** *(relevé du 2026-12-11)*
  - Le retrait d'une machine propose désormais la suppression de ses noms (session du 11/12) : le cas
    vivant est réglé
  - Restent ceux nés avant : quatre `-salon` (machine retirée à l'époque) et `mediamonitor-w11-mel`
    (module décoché). Relevé par sondage : `302` = publié, `502` = module arrêté, `200` sans octet =
    inconnu de Caddy, donc orphelin
  - `mediamonitor-tof-dell-port` ne résout plus du tout : rien à faire
  - **À faire** : une fois, à la main dans le Manager Infomaniak
  - **Écarté** : le bouton « Vérifier la zone » — un sous-domaine se déduit du nom de la machine, donc
    il ne change qu'au renommage ou au retrait d'une machine. Un chantier pour un cas annuel
  - **Priorité** : 🟢 basse

- [ ] **Convertir les 124 fichiers Windows-1252 en UTF-8 avec BOM**
  - Relevé du 2026-11-25 : 116 `.cs`, 4 `.csproj`, 1 `.config`, 1 `.css`, 1 `.ps1`, 1 `.txt` ; 51 ont des
    accents **dans des chaînes** (messages de journal, textes d interface)
  - Le compilateur s en accommode (repli de Roslyn sur l ANSI, vérifié sur la DLL), mais deux fichiers ont
    déjà été corrompus en `U+FFFD` de cette façon : la situation est fragile, pas saine
  - **Méthode** : projet par projet, conversion, contrôle de l absence de `U+FFFD`, compilation, relecture
    du diff. Les diffs sont volumineux (toutes les lignes accentuées changent), à faire à froid
  - **Priorité** : 🟡 moyenne

- [ ] **Regrouper les synchronisations du pare-feu** *(relevé du 2026-12-01 au soir)*
  - Un déblocage d IP déclenche une reconstruction complète des règles : suppression
    puis recréation des cinq blocs. Sur une rafale — six IP débloquées coup sur coup —
    cela fait six reconstructions, et une minute d attente
  - **Déjà fait** : la suppression passait par un listing PowerShell suivi d une suppression
    netsh par règle, huit secondes à elle seule. `Remove-NetFirewallRule` fait les deux
    d un coup, et la sortie standard n est plus redirigée (un tampon plein figeait le
    processus)
  - **Reste à faire** : différer la synchronisation d un demi-seconde après la dernière
    modification, pour qu une rafale n en déclenche qu une seule. À faire dans le moteur,
    pas dans `FirewallHelper`, qui ne voit que l état final
  - **Priorité** : 🟢 basse (le délai client couvre désormais l attente, l interface
    n échoue plus)

- [ ] **Fournisseur GeoIP de rechange** *(repli automatique)*
  - `ipwho.is` épuise son quota par IP publique et le fait payer très cher (72 717 s d attente observées).
    Changer d IP ne suffit pas : le FAI en a redonné une identique
  - `ip-api.com` (45 req/min, sans clé, reverse DNS inclus) et `ipapi.co` (1 000 req/jour) répondent tous
    deux quand `ipwho.is` refuse, testé le 2026-11-25
  - **À faire** : parseur acceptant les deux formats (`success`/`status`, `country`/`countryCode`) et repli
    d un fournisseur à l autre sur 429 — un quota ne bloquerait plus la géolocalisation
  - **Priorité** : 🟡 moyenne (Christophe préfère attendre la reprise du quota avant de décider)

- [ ] **Finitions du PDF NetMonitor** *(relevé du 2026-11-25)*
  - L histogramme n a **pas de légende** pour la part rouge : rien ne dit qu elle représente les
    événements critiques, et « max N » ne permet pas de lire une valeur
  - Une **page presque vide** suit un tableau de quelques lignes. Piste : enchaîner les tableaux depuis la
    page de la carte plutôt que d en ouvrir une systématiquement
  - **Priorité** : 🟢 basse

- [ ] **Traduire `de-DE` et `es-ES`** *(via Autotrad)*
  - Les deux fichiers sont vides (`{}`) ; `fr-FR` (1 192 clés) et `en-GB` (1 193 clés) sont complets
  - Autotrad remplit les JSON depuis les clés détectées dans le code (XAML, C#, HTML)
  - **Priorité** : 🟡 moyenne (dépend d'une passe Autotrad + clé API)

### 🟢 Opportuniste

- [ ] **Renforcer les ACL de `email.config` et des `*.web.config`**
  - Ces fichiers contiennent les mots de passe SMTP et web. Leur ACL actuelle accorde **`BUILTIN\Utilisateurs : Read`**, donc tout compte local peut les lire
  - `icacls` de l'installeur retire l'héritage mais accorde délibérément la lecture au groupe Utilisateurs : la protection porte sur la *modification*, pas la confidentialité
  - **Piste** : ne garder que `SYSTEM` et `Administrateurs`. Les services tournent en SYSTEM et l'UI en `requireAdministrator`, aucun Tray ne lit ces fichiers (vérifié)
  - **Écarté pour l'instant** : Christophe ne veut pas y toucher. DPAPI couvre déjà le vol de fichier, pas la lecture locale
  - **Priorité** : 🟡 moyenne

---

## ✅ Terminé récent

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

### Session 2026-11-27 — accès distant HTTPS, de bout en bout

Objectif : joindre les modules depuis n importe quel navigateur en HTTPS reconnu, sans certificat à
installer sur les clients, et sans rien changer pour qui reste en HTTP. Christophe a acheté
`mcemonitor.org` dans la journée ; le soir, le certificat était émis, le renouvellement planifié et la
passerelle en marche.

**Le module, dans MCEMonitor.UI.** Un onglet « HTTPS » placé après Email et avant On/Off — dix onglets ne
tenaient plus dans 860 px, la marge latérale du style est passée de 12 à 8 px. Il ne figure pas dans
`OngletsModules` : il reste donc visible quand le SMTP ne répond pas, contrairement aux onglets des
modules.

- **une coche en tête** : décochée, tout le reste est grisé et les modules restent servis en HTTP. Aucun
  fichier créé, aucun port ouvert, aucun binaire lancé
- **six fournisseurs DNS** relevés sur la documentation de lego : Infomaniak (en tête, choix de Christophe),
  Cloudflare, OVH, Gandi, Namecheap, deSEC, Hetzner. Les champs sont construits à l exécution selon le
  fournisseur, et les valeurs déjà saisies survivent au changement
- **identifiants chiffrés** en DPAPI, entropie propre au module, un dictionnaire JSON par fournisseur

**lego, téléchargé à la demande.** Pas de bouton : c est l enregistrement des réglages qui déclenche le
téléchargement, et seulement si l accès distant est actif et l outil absent. Fenêtre de progression,
Annuler, et l échec affiché tel quel. Caddy suivra le même chemin.

**Le certificat, par défi DNS.** Aucun port ouvert : lego dépose un TXT `_acme-challenge`, attend sa
propagation, obtient le certificat, l efface. Wildcard `*.mcemonitor.org` **et** domaine racine, émis par
Let s Encrypt, 90 jours, en 44 secondes.

**Le renouvellement** : tâche `MCEMonitor_CertRenew`, quotidienne à 04:00 en SYSTEM. lego ne renouvelle
que s il reste moins de trente jours. Une tâche planifiée ne transportant pas de variable d environnement,
c est MCEMonitor lui-même qui est relancé en `--renew-cert` — traité avant le mutex, comme les actions
planifiées.

**La passerelle** : Caddy standard, téléchargé à la demande. Le Caddyfile est généré depuis les réglages —
un site par sous-domaine, le même certificat wildcard, un relais vers la cible du module, HSTS. Tâche
`MCEMonitor_Caddy` en ONSTART, pour que la passerelle reprenne au démarrage de la machine.

**Une seule machine peut écouter sur le 443.** D où le champ « cible » par module : 127.0.0.1 quand le
module tourne sur la machine de la passerelle, son adresse LAN sinon. Un seul certificat, un seul jeton,
une seule tâche de renouvellement — et les autres machines ne configurent rien.

**Cinq erreurs, toutes trouvées à l exécution.**

- lego 5 a déplacé toutes ses options dans la commande `run` : `--accept-tos`, `--dns` et `--path` la
  suivent obligatoirement, sinon « flag provided but not defined »
- `example.com` est interdit comme email de contact chez Let s Encrypt (`invalidContact`)
- le jeton doit porter **`domain:read`, `dns:read` et `dns:write`** — la documentation de lego annonce deux
  portées là où libdns en exige trois. Infomaniak nomme d ailleurs la manquante dans `context.scopes`, ce
  que le module exploite maintenant
- `caddy start` **ne rend pas la main sous Windows** : l interface attendait sa fin, patientait trente
  secondes puis annonçait un échec alors que la passerelle tournait. Remplacé par `caddy run` lancé sans
  attente, puis surveillance de l API d administration
- une sortie redirigée qu on ne consomme pas remplit son tampon et fige le processus : un lecteur tourne
  désormais en tâche de fond

**Vérifié** : certificat `CN=*.mcemonitor.org` présenté sur le 443, émetteur Let s Encrypt, HTTPS répond en
local ; `MCEMonitor_Caddy` et `MCEMonitor_CertRenew` présentes dans le planificateur.

**Suite — le DDNS, et la chaîne bouclée.** Afraid.org entretenait `skypichat.mooo.com` par une URL de mise
à jour ; un nom acheté chez Infomaniak ne fonctionne pas ainsi, la zone appartenant au compte. Christophe
bascule tout sur `mcemonitor.org` : `GestionnaireDdns` lit l IP publique, lit les enregistrements A de la
zone en une requête, et ne réécrit que ceux qui ont changé. Tâche `MCEMonitor_Ddns` toutes les quinze
minutes — plus fréquente que le renouvellement, un changement d IP coupant l accès immédiatement.

Bug corrigé au passage : un nom complet saisi dans le champ sous-domaine produisait
`net.mcemonitor.org.mcemonitor.org`, le domaine étant ajouté par-dessus. Les deux formes sont acceptées.

**Une erreur de diagnostic, notée pour ne pas la refaire** : `/1/profile` ne sert pas de test « sans aucun
droit ». Elle exige la portée `user_info`, que le jeton n a pas — et c est tant mieux. Un 403 sur cette
route ne dit donc rien de la validité du jeton ; seul `401` signifie qu il est rejeté. Le bon test est
`/2/zones/{zone}`, qui est aussi ce dont le module a besoin.

**Vérifié de bout en bout** : quatre enregistrements A créés et propagés chez Google (`netmonitor`,
`rommonitor`, `systemmonitor`, `mediamonitor` → IP publique), Caddy à l écoute sur le 443, et une requête
TLS locale traversant tout :

```
HTTP/1.1 302 Found
Location: /login?original=%2F
Strict-Transport-Security: max-age=31536000; includeSubDomains
login : 200
```

**Suite — installation sur MCE-SERVER, cinq défauts trouvés en réel.** Le passage de la machine de
développement au vrai serveur a révélé ce qu aucun essai local n avait montré.

- **Caddy n était jamais téléchargé** : `TelechargeurCaddy` existait, mais aucun chemin du code ne
  l appelait. Démarrer la passerelle répondait « Caddy n est pas installé ». Il est désormais installé à
  l enregistrement, dans la même fenêtre que lego, généralisée pour servir les deux
- **la liste des fournisseurs affichait le nom du type** — `MCEMonitor.UI.Partage.FournisseurDns` —
  `DisplayMemberPath` posé en code après `ItemsSource` n étant pas appliqué. Déclaré dans le XAML, plus un
  `ToString()` qui renvoie le nom : WPF l utilise en dernier recours, l affichage est donc garanti
- **le jeton était effacé en passant** : le champ se vidait à la relecture sans rien dire, et l enregistrer
  vide écrasait la valeur. Il suit maintenant la règle d un mot de passe — jamais réaffiché, mention
  « enregistré » à côté, et une saisie vide conserve l existant
- **aucune redirection HTTP vers HTTPS** : `auto_https off` désactive l automatisme de Caddy, y compris sa
  redirection. Un bloc `http://` par site renvoie un 301 permanent, `{uri}` conservant chemin et paramètres
- **ouverture plus lente** depuis l ajout de l onglet : `ChargerConfigHttps` interrogeait l API de Caddy en
  synchrone sur le thread de l interface, avec deux secondes de délai possible, pendant le constructeur de
  la fenêtre. `EstEnMarcheAsync` lève le blocage ; les clics, eux, attendent toujours

**Apostrophes typographiques.** En écrivant les textes du module, les apostrophes avaient été supprimées au
lieu d être remplacées par `’`, seule utilisable dans `{loc:Tr '…'}`. Dix fichiers corrigés, trente-trois
clés dans chaque référentiel. Un remplacement avait frappé du code au passage : « l onglet » existait aussi
dans `is TabControl onglets`. Leçon : un remplacement de texte français doit viser les chaînes visibles,
jamais le fichier entier.

**Migration réalisée** : DEV désactivé (passerelle arrêtée, trois tâches supprimées, dossier `Certs`
conservé), certificat, clé et compte ACME copiés sur MCE-SERVER, passerelle relancée là-bas. Le test local
répond `302` vers `/login` : certificat, relais et module fonctionnent.

**Commit** : `879eb3a` et les cinq précédents de la soirée.

**Commit** : `cdc8e9a` (DDNS).

**Commits** : `d47be05` (onglet inerte), `920fae3` (fournisseurs), `c17c329` (lego), `f1b887b`
(certificat), `cfcfd84` (contrôle du jeton), `1ba792a` (portée nommée), `1a943ca` (renouvellement),
`8f70436` (socle passerelle), `15d743e` (interface passerelle), `b9ba4c1` (démarrage sans attente).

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

### Session 2026-11-28 — publier les autres machines, brider les ports

Objectif : une seule machine expose le 443, mais tout le réseau doit être joignable en HTTPS sous le
même domaine. Christophe fait tourner cinq NetMonitor, plus les autres modules.

**Le nom doit être aplati.** `*.mcemonitor.org` ne couvre qu un niveau : `mce-server.netmonitor.mcemonitor.org`,
qui était l idée de départ, aurait déclenché une alerte de certificat. Les modules des autres machines sont
donc publiés sous `netmonitor-mce-salon.mcemonitor.org`, et le nom saisi est slugifié
(`MCE-SALON`, `Séjour.Accent` et `Çà-et-Là` donnent `mce-salon`, `sejour-accent`, `ca-et-la`).

**La fenêtre « Autres serveurs »**, ouverte par un bouton dans l encart Domaine. Un bloc par machine : IP,
nom, puis une ligne par module avec case de publication, port et aperçu de l adresse. « + Nouveau » en
ajoute, ↻ relance après un démarrage de service.

**Aucun identifiant n est nécessaire.** Le nom vient de la résolution inverse (`192.168.1.19` donne
`serveur-mce.home`), et le type de module du realm annoncé par son 401 sans mot de passe :
`Basic realm="NetMonitor"`. Les quatre modules le font, MediaMonitor compris via `HttpWriter.Write401`.

**Les ports des serveurs web sont bridés**, pour que la passerelle sache où chercher : MediaMonitor
11000-11050, RomMonitor 12000-12050, SystemMonitor 13000-13050, NetMonitor 14000-14050. Le service ramène
au défaut toute valeur hors plage, l enregistre et la signale — sinon le message reviendrait à chaque
démarrage. Les anciens défauts 8081, 8083, 8085 et 8086 disparaissent du code.

**Six défauts, tous vus à l usage.**

- le realm était mal extrait : `Trim('"')` sur `realm="NetMonitor"` donnait `realm="NetMonitor`, qui ne
  correspondait à aucun module — donc aucune coche, aucun port rempli
- la fenêtre avait son propre « Enregistrer » et l onglet le sien : la déclaration semblait perdue. La
  liste est désormais écrite dès la validation
- le balayage des quatre plages prenait 10,5 s : le pare-feu de Windows laisse tomber les paquets des
  ports fermés au lieu de les rejeter. Ports probables d abord, 48 connexions en parallèle, 600 ms de
  délai et arrêt dès que les quatre répondent : 609 ms
- les sous-domaines se saisissaient encore, avec le risque d y glisser un nom à deux niveaux. Ils sont
  calculés, affichés en entier, et suivent le domaine
- le journal se contentait d un décompte. Il décrit maintenant les changements : machine ajoutée ou
  retirée, adresse ou port modifiés, module ajouté ou retiré, et pour l onglet domaine, accès distant,
  DDNS, fournisseur, publication et port de chaque module
- à l ouverture, les machines déjà déclarées sont interrogées en parallèle : on voit ce qui répond sans
  cliquer. Rien n est décoché, pour qu une machine éteinte ne fasse pas perdre sa déclaration

**Une seule passerelle par nom et par port.** Le critère n est pas le nom seul : deux domaines différents
cohabitent, et le même nom sur deux ports aussi. Le contrôle a lieu à l enregistrement — une case qui se
décocherait d office empêcherait de corriger. Le test est une connexion à `https://<nom>:<port>/`,
certificat ignoré, qui ne demande ni jeton ni accès à la zone. En cas de conflit, une popup explique puis
propose « Souhaitez-vous désactiver le module ? » : répondre oui décoche, vide le domaine, remet ports et
sous-domaines par défaut, et laisse l enregistrement supprimer les tâches et arrêter la passerelle. Les
identifiants du fournisseur sont conservés.

Deux pistes abandonnées en chemin, notées pour ne pas les reprendre : un marqueur TXT `_passerelle` lu
pour décider, et une popup « continuer quand même » qui ne faisait que déplacer le problème d un cran.
`GestionnaireMarqueur` ne sert plus qu à laisser une trace dans la zone.

**Interface** : ports devant les adresses, colonne des adresses élargie à 260 px, case de publication
devant chaque module, et un voile sur chaque encart — commandes du pied comprises, sauf Enregistrer — quand
l accès distant est décoché.

**Mise en service réelle — quatre causes successives.** Les douze sites ne répondaient pas, et
chacun des défauts suivants masquait le précédent. Ils sont notés dans l ordre où ils ont été trouvés, parce
que c est cet ordre qui rend la lecture utile.

- **les tâches planifiées se bloquaient.** `--update-ddns` et `--renew-cert` appelaient
  `GetAwaiter().GetResult()` depuis `OnStartup`, exactement comme `--run-gateway` la veille — que j avais
  corrigé seul, sans chercher le motif ailleurs. Interblocage : la tâche tournait toutes les quinze minutes
  et n écrivait aucun enregistrement. Le renouvellement du certificat était condamné de la même façon, à
  quatre-vingt-dix jours
- **une instance fantôme empêchait la relance.** La tâche bloquée restait « En cours » indéfiniment, et
  `schtasks /Run` répondait `ERROR_REQUEST_REFUSED` (`0x800710E0`). Il faut la terminer :
  `schtasks /End` puis `taskkill /F /IM MCEMonitor.exe`. Même chose pour `MCEMonitor_CertRenew`, qui a
  probablement son propre fantôme
- **la fenêtre des autres serveurs écrivait la configuration sans régénérer le Caddyfile.** Caddy servait
  donc les quatre anciens sites, et les nouveaux noms répondaient `200` avec **zéro octet** — ce que j ai
  pris une fois pour un succès, trompé par le code HTTP. Un corps vide n est pas une page
- **l enregistrement des réglages ne régénérait pas le Caddyfile non plus.** Seul le bouton « Démarrer la
  passerelle » le faisait. Avec la cause précédente, cela voulait dire qu aucune modification de domaine,
  de port ou de machine n avait d effet tant qu on ne cliquait pas sur Démarrer

**Vérifié depuis l extérieur, et l ancien DDNS abandonné.** Treize sites répondent en HTTPS sur quatre
machines : les quatre de MCE-SERVER, trois sur `mce11-salon`, trois sur `w11-mel`, trois sur
`tof-dell-port`. *MediaMonitor n existe que sur MCE-SERVER ; les noms publiés par erreur sur les autres ont été
retirés du Caddyfile, leurs enregistrements A sont laissés pour les tests.*

**Les ports HTTP sont fermés** dans la box : 11001, 12001, 13001, 14001 et les anciens 8081/8085 ne répondent
plus depuis l extérieur. Seul le 443 reste ouvert. Le port 80 aussi reste fermé, donc `http://` ne bascule
pas — décision assumée, l HTTPS direct suffit.

**MyAutoDNS n a plus de rôle** : MCEMonitor et la boîte mail passent par `mcemonitor.org`. `skypichat.mooo.com`
peut être abandonné et le logiciel désinstallé.


**Les liens entre modules suivent le schéma.** En HTTPS, les boutons de la barre de navigation
renvoyaient vers `http://<hote>:<port>/` : un port interne, en clair, sur un nom qui ne correspond à aucun
site publié. Cliquer d un module à l autre cassait l accès.

Les quatre modules lisent désormais `X-Forwarded-Proto`, que Caddy place sur chaque requête relayée, et
reprennent le nom d hôte reçu en remplaçant le préfixe du module :
`netmonitor-mce11-salon.mcemonitor.org` devient `rommonitor-mce11-salon.mcemonitor.org`, nom que le
certificat wildcard couvre déjà. Un paramètre `https` traverse les signatures, et la détection vit dans un
`EstHttps(ctx)` par module.

Rien ne change en HTTP : sans l en-tête, les liens restent `http://hote:port`, que l accès se fasse par IP,
par nom local ou par localhost. **Cas non couvert, assumé** : un module publié sous un nom qui ne commence
pas par le sien verrait tous ses boutons pointer vers la même adresse.

**Vérifié de bout en bout** : douze sites sur trois machines — les quatre de MCE-SERVER, les quatre de
`mce11-salon`, les quatre de `w11-mel` — chacun servant la page de connexion de son propre module
(`Connexion - NetMonitor`, `Connexion - RomMonitor`, …), avec un seul certificat et un seul port 443.

**Toujours en suspens** : la box ne redirige pas le port 80, donc `http://` ne bascule pas vers `https://` —
les blocs de redirection existent, ils ne reçoivent jamais la requête.

**Commits** : `214c2cf` (sites, plages, fenêtre), `003f631` (journal, sous-domaines, vérification à
l ouverture), `30866f1` (marqueur), `4674099` (voiles), `3424da5` (refus nom et port), `2ba3b7d` (tâches planifiées), `19caddb` (Caddyfile), `028ff9f`
(liens entre modules).

### Session 2026-11-27 (soir) — HTTPS public : le 443 disputé, trois pièges d asynchrone

Le certificat était bon, la passerelle prête, et pourtant `https://netmonitor.mcemonitor.org` renvoyait
`ERR_CERT_AUTHORITY_INVALID` depuis un navigateur extérieur.

**Apache tenait le 443.** `netstat` désignait un PID écouteur, `tasklist` le nommait : `httpd.exe`, session
Services. C était XAMPP, installé pour la base Kodi de Christophe. Le certificat présenté n était donc pas
celui de Caddy mais l auto-signé d Apache, qui n avait jamais laissé la place.

Distinction utile, et source d une fausse crainte : **la base Kodi tourne sous MariaDB** (`mysqld.exe`,
port 3306), **pas sous Apache**. Arrêter Apache ne coupe pas Kodi. Apache est désactivé du démarrage
XAMPP — `Apache=0` dans `[Autostart]` de `xampp-control.ini` — et le 443 est enfin libre.

**Trois défauts d asynchrone, tous invisibles à la lecture.** Une fois Apache écarté, la passerelle
démarrait bien à la main, mais jamais au démarrage de la machine. La cause a demandé trois corrections
successives, chacune masquant la suivante.

- **le tube brisé** : Caddy était lancé avec sa sortie redirigée, puis `--run-gateway` se terminait. Le tube
  cassait, et Caddy mourait à sa première écriture de journal. Il démarrait, puis s arrêtait une seconde
  plus tard. Plus aucune redirection : Caddy écrit dans le vide et survit à son parent. Contrepartie
  assumée, ses messages d erreur ne vont plus dans notre journal
- **le thread bloqué** : la boucle d attente appelait `EstEnMarche()` en synchrone, jusqu à trente fois,
  chaque appel coûtant deux secondes de délai possible. Le bouton « Démarrer la passerelle » figeait la
  fenêtre près d une minute. Tous les appels passent en `EstEnMarcheAsync`, y compris dans l arrêt et le
  rechargement
- **l interblocage** : `DemarrerAsync().GetAwaiter().GetResult()` depuis `OnStartup` bloque le thread de
  l interface, sur lequel les continuations `await` veulent reprendre. Chacun attendait l autre. Le
  processus ne finissait jamais, Caddy n était jamais lancé, et la tâche restait **« En cours »** (`0x41301`)
  — donc jamais relancée. `Task.Run` sort du contexte, et `Environment.Exit(0)` garantit que la tâche voit
  le processus se terminer

**Vérifié** : `schtasks /Run` rend `Dernier résultat : 0`, puis un vrai redémarrage de MCE-SERVER donne les
quatre sous-domaines en `302`, `TLS 0`, sans un clic. Le journal porte la ligne `Passerelle démarrée`, datée du démarrage de Windows.

**Deux ajouts d interface, demandés en cours de route.**

- **veille de l onglet** : l état n était lu qu à l ouverture de MCEMonitor. Une passerelle démarrée
  entre-temps laissait le bouton « Démarrer » actif devant un service qui tournait déjà. Tant que l onglet
  HTTPS est affiché, l état est interrogé toutes les cinq secondes, un seul appel à la fois, et la veille
  s arrête dès qu on le quitte
- **pastille « État de la passerelle »** à droite de la coche, pour éviter de descendre jusqu aux boutons :
  gris quand l accès est désactivé, vert quand Caddy répond, ambre quand il est absent, avec infobulle

**Le journal n archivait rien.** `DemarrerSession` vidait `MCEMonitor.log` à chaque ouverture de
l interface — donc à la seconde où Christophe l ouvrait pour chercher ce qu avait fait la tâche au
 démarrage. Le fichier précédent est désormais renommé `MCEMonitor.1.log`, et la session courante repart
seule.

**Deux écarts notés pour plus tard.** Ma boucle d attente annonce « quinze secondes » là où trente tours de
2,5 s en autorisent soixante-quinze : sur MCE-SERVER, quarante-huit secondes se sont écoulées avant
`Passerelle démarrée`. Sans conséquence — la veille de l onglet affiche l état — mais le message ment sur
son propre délai. Et la surveillance continue de la passerelle a été écartée : un petit Tray serait le bon
endroit, il tourne en permanence.

**Releases** : la version compilée s annonce `3.5.1`. Le tag `v3.5.0` porte sur une version dont la
passerelle ne démarrait pas seule — à ne pas publier.

**Commits** : `988f90c` (tube, thread, archivage), `0f2284a` (interblocage), `00f59d9` (état et pastille).

### Session 2026-11-26 — WinDivert, Ricochet et Call of Duty

**Le symptôme.** Call of Duty refusait de démarrer. Ricochet, son anti-cheat noyau, ne tourne pas tant
qu un pilote de capture réseau est chargé — la documentation d OpenNetLimit, qui embarque le même
WinDivert, le dit noir sur blanc [1]. Le précédent GoodbyeDPI est identique : les joueurs devaient
supprimer le service, pas seulement l arrêter. Or fermer NetMonitor laissait `WinDivert64.sys` en
mémoire jusqu au redémarrage.

**Trois défauts se cumulaient**, et le troisième était la cause première.

- le pilote : `WinDivertClose` ferme le handle mais laisse le service noyau en place. `PacketCaptureService.Stop()`
  lance désormais `sc stop WinDivert`, avec un délai court — ce code tourne dans le cleanup, qui ne
  dispose que de deux secondes
- le superviseur : MCEMonitor arrête ses modules par `Process.Kill`, qui ne laisse aucune chance au
  service d exécuter son propre nettoyage. La décharge est donc aussi déclenchée côté MCEMonitor
- la communication surtout : le Tray écrivait `shutdown` dans un tube ouvert **en écriture seule**, puis
  le refermait aussitôt. Le service répondait — `Pipe is broken` —, l exception sortait du handler
  **avant** la ligne qui planifie `Environment.Exit`, et le service ne s arrêtait donc jamais proprement.
  Le Tray le tuait cinq secondes plus tard. L arrêt est maintenant planifié avant la réponse, l écriture
  protégée, et le Tray ouvre le tube en lecture-écriture. Ce défaut existait depuis toujours : tout le
  nettoyage d arrêt (fermeture de la capture, disposition de GeoIP) était silencieusement sauté

**La gestion du conflit.** Une liste d exécutables surveillée par le service rend la chose automatique :

- réglages `WinDivertEnabled` (défaut vrai) et `DriverConflictProcesses` (défaut `cod.exe`), même
  mécanisme que `CrawlerPatterns`, modifiables à chaud
- toutes les trois secondes, les processus en cours sont comparés à la liste. Au premier conflit la
  capture est arrêtée et le pilote déchargé ; à la disparition du processus elle est reconstruite —
  `Stop()` annulant le jeton et fermant le canal, il faut réinstancier `PacketCaptureService`
- un module « Pilote de capture (WinDivert) » dans les Règles porte la coche et la liste, une entrée par
  ligne
- une pastille dans la barre d état, après celle de GeoIP : verte quand la capture tourne, ambre pendant
  un conflit, grise quand le pilote est désactivé
- le Tray prévient avec ses moyens existants — icône d avertissement, infobulle « Capture suspendue
  (cod.exe) », son déjà en place. Aucun mécanisme nouveau. La lecture tolère l absence des champs, pour
  qu un Tray à jour fonctionne avec un service plus ancien

**Finitions.** Le vert des trois pastilles était écrit trois fois avec deux teintes : une constante
`VertStatut` désormais. L ambre du conflit suit celui des titres d alerte (`#FFB900`) plutôt qu un orange
vif étranger à l interface. `Stop()` appelé par `Dispose()` fermait deux fois et lançait deux `sc stop` :
une garde règle cela. Enfin, les clés ajoutées au fichier de configuration portent leur commentaire de
section, au lieu d échouer collées sous le bloc voisin.

**Vérifié en conditions réelles** : quinze minutes de Call of Duty avec le pilote déchargé et le Tray en
avertissement, puis reprise automatique à la fermeture du jeu — journal à l appui, pilote `RUNNING` de
nouveau, `cod.exe` disparu.

**Commits** : `20c1b57` (décharge du pilote), `8df298a` (surveillance des conflits), `de05040` (ambre),
`c4b7e74` (double arrêt), `af849cc` (commentaires de section).

[1] OpenNetLimit : « Some kernel anti-cheat systems, Riot Vanguard and Call of Duty s Ricochet among
them, won t run while any packet driver is loaded ». Même constat documenté pour GoodbyeDPI.

### Session 2026-11-25 (publication) — version 3.1.0 et consolidation des notes

**Passage en 3.1.0.** Tag `v3.1.0` posé sur le commit courant, `dfac534`, puis poussé — GitVersion
fabrique la version depuis les tags, donc le tag précède la compilation. Rien n est écrit en dur : les
csproj ne portent aucune version, `build.bat` lit celle de `MCEMonitor.exe` pour l installeur, et
`BuildAndroid.bat` fait `git describe` pour `ApplicationDisplayVersion`, avec `versionCode =
majeur×10000 + mineur×100 + correctif`, soit **30100** pour la 3.1.0.

**Les notes de la branche 3.x sont condensées en une seule page**, publiée sous le nom
« MCEMonitor 3.1.0 WPF » — par symétrie avec « MCEMonitor 2.3.10 WinForm ». Les releases 3.0.6, 3.0.8,
3.0.9 et 3.0.10 ont été supprimées, leurs notes fondues dans la nouvelle : même choix que pour la
branche 2.x.

Les **tags git sont conservés** (`v3.0.6` à `v3.0.10`) : l historique reste consultable, et GitVersion
part toujours du plus récent, `v3.1.0`. Seules les releases ont disparu.

Livrables joints à la release : `MCEMonitorSetup-3.1.0.0.exe` (110,7 Mo) et `MCEMonitorClient.apk`
(37,6 Mo, `versionCode 30100`).

### Session 2026-11-25 (fin) — acquitter un BSOD depuis le Tray

Un crash survenu la veille maintenait l icône du Tray en alerte critique, et le seul moyen de la faire
taire était « Vider la liste » — c est-à-dire perdre l information. Le vrai besoin était ailleurs :
dire « j ai vu », sans rien effacer.

**La popup du Tray porte désormais une croix** à droite de chaque ligne de crash, et seulement celles-là :
CPU, RAM et températures n en ont pas. Le clic acquitte le BSOD auprès du service, qui note la date dans
`bsod_history.json` ; `GetProblems()` cesse de le signaler, `WorstSeverity` retombe à `ok`, et l icône
redevient normale dans l instant — la sévérité est relue sans attendre le minuteur, et la popup se referme.

- rien n est supprimé : la ligne reste dans l interface, le dump reste sur disque, l historique reste
  complet. C est un acquittement, pas un effacement
- les 24 heures demeurent en filet de sécurité : sans intervention, un crash cesse de sonner de lui-même
  le lendemain. Les deux règles cohabitent
- chaque crash porte son propre acquittement : un événement plus récent rejoue l alerte
- IPC `ack-bsod <ticks>|<code>`, et tolérance d une seconde sur l horodatage — la date fait un
  aller-retour par le canal et le JSON, où une égalité stricte échouerait sur un arrondi

`BsodHistory.cs`, l un des fichiers encore en Windows-1252, est converti en UTF-8 avec BOM au passage.

**Vérifié en conditions réelles** par Christophe, après installation et redémarrage du service et du Tray :
crash retiré de la popup, icône revenue à la normale immédiatement, clients à jour sans intervention, et
alerte toujours présente dans l historique.

**Commit** : `73e7b45`.

### Session 2026-11-25 (suite) — statistiques et carte dans le PDF, boîtes d alerte

**Le rapport PDF ne contenait que des tableaux.** Il ouvre désormais sur une page de statistiques
dessinée entièrement par `XGraphics` — rectangles et texte, aucune image, donc net à n importe quel
agrandissement : bandeau de synthèse (alertes, IP distinctes, pays, sévérité maximale), activité par
heure sur vingt-quatre barres avec la part critique empilée en rouge, puis quatre classements —
sévérités, pays d origine, détecteurs, ports locaux. Les ports portent leur nom usuel (`445 — SMB`,
`3389 — RDP`) pour que le chiffre parle à qui lit la feuille.

Nouveau fichier `PdfGraphiques.cs` (primitives : barres horizontales, histogramme, bandeau), section
`Stats`, case « Statistiques et graphiques » dans la fenêtre d export, `stats` dans le formulaire web.

**La carte des pays** suit, sur sa propre page : choroplèthe rendu **hors écran** par
`CountriesMapPanel.RendrePng()`, avec un viewport de taille imposée (1800×900). Fond blanc et pays sans
alerte en gris très clair — à l écran ils prennent la couleur de bordure du thème, presque noire, ce qui
aurait donné une feuille entièrement sombre. Les styles d écran sont rétablis en sortie.

- une image ne peut pas passer par le canal IPC, qui lit un seul bloc de 4096 octets : l interface dépose
  le PNG dans `%ProgramData%\MCEMonitor\NetMonitor\pdf_map.png`, le service le lit, vérifie sa
  signature et **le supprime** — une carte oubliée ne doit jamais resservir
- la carte porte sur **toutes** les alertes, comme les autres graphiques. Cela demandait un agrégat de
  pays global qui n existait pas : `GlobalStats` expose maintenant `TopCountries` et
  `AlertsByCountryCode`, calculés par `StatsBuilder`. Le périmètre mixte de la page disparaît

**Trois pièges rencontrés, tous vérifiés à l écran.**

- `DessinerStatistiques` ne renvoyait pas sa position finale : les tableaux se seraient dessinés par-dessus
  les graphiques. Elle la retourne, et l appelant enchaîne dessus
- un export ne demandant que la carte commençait par une page réduite au titre, la carte ouvrant
  systématiquement une nouvelle page. Elle se pose désormais sous l en-tête quand la page est vierge
- surtout : **WPF ne construit le contenu d un onglet qu au premier affichage**. `MapActivePanel` valait
  donc `null` tant que l onglet Statistiques n avait pas été ouvert, et l export produisait un rapport
  sans carte. Les essais précédents passaient tous par cet onglet, d où l illusion. La carte est
  maintenant rendue par un panneau créé pour l occasion, hors arbre visuel

Côté mise en page, deux corrections signalées sur une capture : les chiffres du bandeau débordaient sous
leur cadre, et les cadres des cases comme les pistes grises des barres dessinaient une grille de traits
horizontaux et verticaux sans apporter d information. Fonds clairs sans bordure, pistes supprimées.

**Les boîtes d alerte ne s affichaient pas dans trois modules.** En lançant MediaMonitor.UI, le message
affiché était « Ressource `Erreur` introuvable » — alors que la boîte voulait dire « Accès refusé ».
Cause : les thèmes de MediaMonitor, NetMonitor et RomMonitor ne définissent pas la clé `Erreur`, si bien
que le `FindResource` de `FenetreDialogue` levait avant d avoir peint la boîte, et l exception remontait
au gestionnaire global. Corrigé par `TryFindResource` avec couleur de repli dans les six copies, plus la
clé manquante ajoutée aux trois thèmes qui l oubliaient.

**MediaMonitor.UI s ouvre au centre de l écran** : elle n avait aucune `WindowStartupLocation` et Windows
la plaçait en cascade, trop bas. Vérifié par mesure — 1300×750 posée à (310,141), centre à (960,516),
exactement celui de l écran utile.

**Vérifications.** Rendu Windows du PDF (moteur `Windows.Data.Pdf`, indépendant du visualiseur) :
88 rectangles, aucun trait, aucune couleur blanche sur la page des graphiques. Les lignes blanches vues
sur les barres à fort zoom sont des **jointures de tuiles du visualiseur**, pas un défaut du document —
invisibles sur fond blanc, elles ne se voient que sur une barre colorée. Appel direct du service :
`export-pdf History` donne 65 ko sur une page, `Stats,Map,History` 212 ko sur quatre pages, carte en
page 2, fichier consommé.

**Commits** : `fa28df2` (statistiques), `d59f8eb` (carte globale), `ba8d1c7` (boîtes d alerte, centrage,
carte indépendante de l onglet).

### Session 2026-11-25 — PDF refondu, réveil programmé, GeoIP et encodages

**Le PDF de NetMonitor ne ressemblait plus à l interface.** Il imprimait tout, dans un ordre hérité,
avec des colonnes que l écran n affiche plus et des dates répétées à chaque ligne. Refonte complète :
A4 paysage, colonnes choisies pour leur utilité (Sens, Sévérité, Pays, FAI, Organisation, Reverse DNS,
Liste), ports et dates redondantes écartées — l heure figure une fois en tête de groupe, pas sur chacune
des lignes.

- `PdfSection` (énumération) et `ExportPdfWindow.xaml` : cinq cases à cocher — intrusions, bloquées,
  audit, statistiques, carte — plus Annuler / Exporter. Styles locaux (`BoutonSecondaire`, `BoutonAccent`,
  `BoutonFantome`), `Foreground` explicite sur les cases, sans quoi le thème clair les rendait illisibles
- IPC `export-pdf` acceptant la liste des sections, et formulaire `.export-pdf` sur la page web
- `ListeConfiance()` déduite de l origine de l IP, plutôt que du champ stocké — même règle que l UI
- dix sévérités couvertes : `Info`, `ToCheck`, `Crawler` et `Whitelisted` manquaient, leurs lignes
  sortaient sans pastille ; colonne Sévérité fixée à 62 px
- pastilles centrées sur une largeur réservée, égale au plus long libellé du tableau et non à la largeur
  de chaque cellule ; quadrillage et cadre fermé dessinés à chaque page

**Un piège PdfSharpCore.** `XGraphics.Dispose()` ne libère pas son créneau de dessin : appeler `Dispose`
avant de dessiner le pied de page d une page suivante lève une exception. La liste des graphiques est
donc conservée jusqu à la fin, et les pieds sont dessinés dans le graphique de leur propre page.

**WakeMonitor — réveil programmé.** Le module savait réveiller une machine à la demande, pas à l heure
dite. Trois pièces : `WolSender.cs` (paquet magique de 102 octets, vérifié), `WolScheduleSettings.cs`
et `PlanificationWol.cs` pour la tâche `MCEMonitor_WolSchedule`, quotidienne en SYSTEM. La fenêtre des
MACs devient « Machines à réveiller » : une coche par machine, une heure, une minute, deux flèches ▲▼,
bouton Appliquer dans le pied. `FlecheReglage` rejoint `Themes/Styles.xaml` (20×15, police 8) et sert
aussi à l arrêt programmé On/Off, dont les colonnes s alignent (118/90/124/90, champ Heure et ComboBox
à x=178).

Deux corrections d affichage au passage : l encadré `Wake.MacHelp` de l onglet, disparu lors d une
refonte précédente, est rétabli ; et le champ MAC ne laissait plus son indice grisé collé au curseur,
faute d un `MetAJourIndice()` appelé après reformatage.

**SystemMonitor** : la grille des réglages comptait quatre `RowDefinition` pour cinq lignes de contenu,
la dernière se retrouvait rognée. Cinquième ligne ajoutée, colonne des libellés à 210 px, marge 10 px.

**Android — historique des alertes RomMonitor.** `/api/detail` publie désormais les trente dernières
alertes ; la page de détail les présente sous une section « HISTORIQUE ». La carte des TOP IPs, elle,
a été retirée des deux pages de détail : elle n apportait rien à la lecture.

**GeoIP — le quota brûlait à chaque redémarrage.** Diagnostic de départ : les IP de confiance
s affichaient sans pays ni FAI. Cause : le cache vivait en mémoire seulement, si bien que chaque
redémarrage du service redemandait la géoloc d IP déjà résolues. Ces rafales épuisaient le quota
d `ipwho.is` — 150 IP redemandées pour rien à chaque compilation.

- cache persistant `geoip_cache.json` : relu au démarrage, 5 000 entrées au plus, purge au-delà de
  sept jours, écriture groupée au plus toutes les dix secondes (drapeau `_cacheModifie`), sauvegarde
  forcée au `Dispose`
- `Retry-After` respecté : le service imposait un plancher de 24 h, prolongeant la pause au-delà du
  délai réclamé par l API. Bornes désormais 5 min – 48 h
- indicateur dans la barre d état, après l état de la surveillance : pastille verte (résolutions
  actives), rouge (quota épuisé), grise (géolocalisation désactivée), infobulle donnant la date de
  reprise ou le nombre d IP en cache. Commande IPC `get-geoip-status` → `GeoIpStatusDto` →
  `GetGeoIpStatusAsync()`

Constat du soir : redémarrer la box **n a pas changé l IP publique** (`90.48.71.48` avant comme après),
donc le quota est resté consommé. `Retry-After` annonçait 72 717 secondes, soit une reprise vers 14:30
le lendemain. Deux fournisseurs de rechange testés le même soir, réponse immédiate dans les deux cas :
`ip-api.com` (45 req/min, sans clé, fournit même le reverse DNS) et `ipapi.co` (1 000 req/jour). Le
parseur actuel est propre au format d `ipwho.is` : basculer demande de lire aussi `status` et
`countryCode`.

**Encodages — les caractères du journal.** Christophe a remarqué `[WARN] [GEOIP] Quota �puis� � pause`.
Le journal n était pas en cause : le caractère de remplacement était **écrit en dur** dans deux fichiers
sources — 48 occurrences dans `GeoIpService.cs`, 33 dans `WakeMonitor/Program.cs` —, corrompus lors
d une relecture en UTF-8 d un contenu Windows-1252.

Accents restaurés mot par mot, en repartant des codepoints réels. Leçon retenue : ma première passe a
raté neuf mots pour avoir conservé le « e » de la forme non accentuée (`d�emarrage` au lieu de
`d�marrage`). Les deux fichiers, jusqu ici en Windows-1252 sans BOM, passent en UTF-8 **avec** BOM comme
le reste du projet : sans BOM, l accident peut se reproduire au premier outil qui rouvre le fichier en
ANSI. Fins de ligne inchangées, 0 `U+FFFD` dans tout le dépôt.

**Découverte au passage, non traitée** : 124 fichiers texte du dépôt sont en Windows-1252 —
116 `.cs`, 4 `.csproj`, 1 `.config`, 1 `.css`, 1 `.ps1`, 1 `.txt` —, dont 51 avec des accents dans des
chaînes de code. Le compilateur s en sort : Roslyn tente l UTF-8, échoue sur les octets invalides et se
rabat sur l ANSI. Vérifié sur la DLL produite, qui contient bien « NetMonitor.Service démarré (langue = …) »
alors que ce message vient d un fichier ANSI. La situation reste fragile, pas cassée.

**Commits** : `f12d4d9` (cache GeoIP et indicateur), `d3ad351` (accents, BOM, pastille 12 px).

### Session 2026-11-24 — traduction des interfaces, jusqu au bout

**Les 725 libellés `{loc:Tr}` des cinq interfaces** existent désormais en `fr-FR` et `en-GB` : colonnes,
boutons, descriptions, libellés des sélecteurs d origine et de patterns. 168 clés ajoutées.

**25 valeurs anglaises restaient en français**, planquées dans des clés techniques — `Email.Test.AuthSuccess`
valant encore « Authentification réussie. », `Wake.ConfigSaved`, `MediaMonitorForm.Title`… Les contrôles
précédents portaient sur les **clés**, jamais sur les **valeurs** : ils ne pouvaient pas les voir. Un
contrôle des valeurs a été écrit pour les débusquer.

**Deux écueils, notés pour la suite.**

- Les insertions ligne à ligne cassaient le JSON : le fichier mêle phrases et clés techniques
  (`App.Title`, `Rom.Info`) sans être trié, et mes insertions tombaient après des lignes sans virgule.
  Deux restaurations `git checkout` plus tard, la méthode est passée au **parseur** : on lit l objet,
  on ajoute les clés, on réécrit tout — phrases triées, techniques à leur place.
- Le contrôle par `grep` **ment sur les antislashs** : il comparait le texte brut du JSON (`\\\\`) à
  celui du XAML (`\\`) et signalait un faux manquant sur « Ouvrir le dossier C:\\Windows\\Minidump ».
  Seul un parseur dit la vérité.

**Sur les apostrophes**, vérifié également : aucune clé du XAML n en contient (la syntaxe `loc:Tr '…'`
l interdirait), et aucune variante `'` contre `’` ne se contredit entre le XAML et les fichiers.

**Vérifié à l écran** par Christophe : le thème clair est bon, boîtes de dialogue thémées comprises.

Les référentiels font **1 073 clés** en français et **1 074** en anglais. Le contrôle rituel des cinq
interfaces est muet, hors les six noms propres de modules.

**Release 3.0.10** : *(release supprimée le 2026-11-25, notes reprises dans la 3.1.0 WPF ; le tag `v3.0.10` reste dans l historique)* tag posé sur `955feca`, publiée et marquée Latest — installeur
`MCEMonitorSetup-3.0.10.0.exe` (110,7 Mo) et APK `com.mcemonitor.client-Signed.apk` (37,5 Mo,
`versionCode 30010`). C est GitVersion qui fabrique la version depuis les tags : le tag doit être posé
**avant** la compilation, `build.bat` lisant ensuite la version dans l exécutable pour l installeur.

Note publiée : coches de blocage automatique, seuil des processus réglable, signatures par catalogue
Windows, colonne Liste et origines nommées, actualisation suspendue, boîtes thémées et traduction
complète, page des serveurs Android épurée.

### Session 2026-11-24 — opportunistes : boîtes, traductions, seuil réglable

**Les boîtes de dialogue.** Les 190 `MessageBox` WinForms des interfaces sont remplacés par une boîte
WPF au style des modules : fond, bordure, accent et icône issus du thème, titre dans l'en-tête, croix
discrète, boutons Oui / Non ou OK. Chaque module porte **sa propre copie** (`Boite.cs` +
`FenetreDialogue`), les modules étant indépendants : rien n est partagé. Les sept `App.xaml.cs` gardent
leur `MessageBox` — ils traitent les exceptions non récupérées au démarrage, avant que les ressources de
thème soient chargées, où une boîte thémée lèverait une seconde exception.

**Les traductions.** 186 messages passent par `LanguageManager`, **148 clés** ajoutées en `fr-FR` et
`en-GB` (908 et 863 au total). Les messages interpolés deviennent des clés à paramètres via
`string.Format`, pour que l ordre des mots reste celui de la langue cible. Les `\n` du source sont
dé-échappés à l écriture, sans quoi `LanguageManager` ne les aurait jamais retrouvés.

**Un piège corrigé en route.** L automatisation avait produit `LanguageManager.Get("X") ?? "X" + suite` :
`??` étant moins prioritaire que `+`, la concaténation se retrouvait avalée et le message tronqué dès que
la clé existait. Fichier restauré, tout parenthésé, vérifié par recherche.

**Le seuil des processus.** La constante `SeuilProcessus` (10 %) devient `ProcessThresholdPercent`,
réglable depuis l onglet Configuration de SystemMonitor.UI, bornée entre 1 et 100, relue à chaud.

**Nettoyages.** `warning.png` et `critical.png` du Tray RomMonitor supprimés (déclarés en ressource, plus
chargés depuis la bascule vers `hdd-critical.png`) ; `Theme.cs` du client de configuration supprimé
(palette WinForms sans lecteur) ; overlay de lecture de la popup MediaMonitor retiré, il se superposait aux
logos de chaîne et d enregistrement.

**Deux items clos sans travail** : le gris des en-têtes était déjà harmonisé à `#D6D6D6` dans les quatre
modules, et les deux `ForceTick demandé via IPC` sont des messages exacts. L aperçu de courbe étendu aux
alertes globales a été **écarté** par Christophe.

### Session 2026-11-24 — liste de confiance lisible et actualisation suspendue

**La colonne « Liste ».** Le tableau des alertes ignorées ne disait pas quelle liste avait retiré
l'alerte. Un champ `TrustedList` porte désormais le nom : Microsoft, Google, ou vide. Distinct de
l'origine, qui décrit la nature de l'IP et mélange scanners, robots et blacklist. Les entrées
antérieures au champ le déduisent de leur origine, pour ne pas afficher un tiret sur une IP dont on sait
pertinemment d'où elle vient.

**Les origines manquantes.** `IpOrigin` ne connaissait que Scanner, Crawler, Bot, Microsoft, Blacklist et
Whitelist : les 135 IP Cloudflare et réseau local de l'audit n'avaient aucune origine, et la colonne
affichait un tiret gris sur fond transparent — une cellule vide. Deux valeurs ajoutées, **Cloudflare**
et **Local**, classées par `SeverityScorer`, avec leurs badges orange et gris bleuté. L historique
d'audit est reclassé au chargement (`[AUDIT] 135 origine(s) précisée(s)` dans le journal). Le cas
réellement indéterminé affiche maintenant un badge **« Inconnu »** explicite — il n en reste que cinq,
les ajouts manuels de liste blanche.

**Trois chaînes muettes réparées**, toutes de la même famille : l information existait côté service et
mourait en route, sans erreur.

  - `get-alerts` ne projetait pas l'origine : l'historique des intrusions affichait « Inconnu » sur ses
    42 lignes ;
  - le groupage de l'audit ne recopiait pas l'origine : la colonne du tableau vert était vide malgré des
    événements qui la portaient ;
  - la colonne « Liste » liait une propriété absente de la classe de ligne — WPF ne signale rien, il
    affiche du vide.

**Actualisation automatique suspendue.** Elle tourne toutes les 5 s dans l UI, toutes les 20 s sur la
page web, et ramenait la vue au point zéro au moment où on la lisait. Elle se tait désormais dès qu on
touche à un filtre, à une recherche ou à un tri de colonne, et reprend par n importe quel bouton
d'actualisation. Un bandeau le signale : dans la barre d'état de l UI, et sur la page web avec un bouton
**Reprendre**.

**Largeurs.** « Tentatives » était coupé : renommé **« Nb/T »** (70 px, 60 sur le web) dans les quatre
tableaux, les deux interfaces portant enfin le même nom. Colonne Liste à 115, colonne IP à 165 — les
adresses s'affichaient tronquées en `20.250.119-`.

**Constat non traité, volontairement** : les colonnes Pays, FAI et Organisation du tableau vert restent
vides. Le quota d ipwho.is est épuisé (`HTTP 429`, pause de 24 h), et les compilations répétées
relancent le rattrapage de géolocalisation à chaque redémarrage du service. Piste notée : ne pas
interroger l API pour les IP dont l'origine est déjà connue (Microsoft, Cloudflare, Google, local), soit
98 % des appels. Christophe a préféré ne pas y toucher pour l instant.

### Session 2026-11-24 — signatures par catalogue Windows

Les exécutables Microsoft revenaient sans arrêt dans la liste des processus à approuver, malgré une
approbation. La cause n était pas l approbation mais la **lecture de la signature** : la quasi-totalité des
binaires de Windows 10 et 11 — `svchost`, `smartscreen`, `DeviceCensus`, `cleanmgr`, `MoUsoCoreWorker`,
`GameBarPresenceWriter`, `SoftLandingTask` — ne portent aucune signature dans le fichier. Ils sont signés
par un **catalogue** : un `.cat` rangé dans `CatRoot`, relié au binaire par le hash de son contenu.
`TryGetAuthenticodePublisher` n appelait `WinVerifyTrust` qu avec `WTD_CHOICE_FILE`, donc ces binaires
passaient pour non signés : ni auto-trust « signé Microsoft », ni filtre système, et une entrée dans la
liste à chaque nouvelle connexion.

**Lecture des catalogues** : `CryptCATAdminCalcHashFromFileHandle` puis `CryptCATAdminEnumCatalogFromHash`,
le `.cat` trouvé étant lui-même signé en dur. Résultat mémoïsé 30 minutes par chemin : hacher un binaire de
plusieurs mégaoctets à chaque paquet aurait coûté cher.

**Paquets du Store** : pas de catalogue dans `CatRoot`. L éditeur est lu dans `AppxManifest.xml`. Ce n est
pas une preuve cryptographique — le dossier `WindowsApps` est en lecture seule et protégé par
TrustedInstaller, falsifier ce manifeste suppose déjà les droits SYSTEM — mais c est un faisceau suffisant
pour ne pas noyer la liste.

**Plus d entrée `[no-path]::Nom`** à l approbation : cette clé ne peut correspondre à aucun chemin réel, et
le processus revenait indéfiniment. L approbation est refusée, avec un message dans le journal.

Vérifié en appelant le service compilé : `smartscreen`, `DeviceCensus`, `cleanmgr` et `svchost` donnent
`O=Microsoft Corporation` ; le paquet `MicrosoftStartFeedProvider` donne `CN=Microsoft Corporation` ;
`Discord.exe` reste `CN=Discord Inc.` ; `MCEMonitor.Languages.dll` ne donne aucun éditeur.

Installé sur le serveur Windows 10 de Christophe et sur le PC de dev. À confirmer sur la durée.

### Session 2026-11-24 — coches de blocage automatique dans MCEMonitor

L onglet NetMonitor de MCEMonitor montrait les seuils des détecteurs — fenêtre de scan de ports, seuil,
beaconing, jitter — qui ne se règlent qu une fois, et une seule case de blocage. Il affiche désormais ce
qui se change au quotidien : l interrupteur principal, puis les cinq catégories, chacune avec sa pastille
colorée : critiques, inconnues, scanners, robots officiels, robots génériques. Enregistrer suffit à bloquer
une catégorie sans ouvrir NetMonitor. Les seuils restent dans NetMonitor.UI, où ils étaient déjà.

**Le bug qui comptait.** L enregistrement réécrivait `NetMonitor.config` en entier avec huit clés.
Tout le reste disparaissait : `CriticalPatterns`, `ScannerPatterns`, `SafePatterns`, `WhitelistPatterns`,
`IgnoredNetworks`, `CrawlerPatterns`, `BlacklistLevel`, `BlacklistLastUpdate`, GeoIP, `IpLookupUrl`, les
listes officielles Microsoft et Google. Le service repartait sur ses valeurs par défaut, sans un mot dans
les journaux. Un `File.WriteAllLines` remplacé par une fusion : les valeurs sont remplacées sur place, les
clés absentes ajoutées à la suite du bloc, le reste recopié tel quel. Vérifié sur une copie de la
configuration réelle : aucune clé perdue, `BlacklistLastUpdate` intacte.

**Le style.** Une pastille ronde plutôt qu'une case : la couleur vient de la propriété `Tag` du `CheckBox`
(`Style CocheColoree`), et chaque thème porte ses teintes (`PastilleCritique`, `PastilleInconnue`,
`PastilleScanner`, `PastilleRobot`, `PastilleCrawler`) — plus soutenues en thème clair, où les teintes du
sombre disparaissent. Le point intérieur mesure un nombre pair de pixels (`Width="8"`) : à 7, centré dans
une boîte de 16, il tombait sur un demi-pixel et le lissage le décalait visiblement.

**Les messages.** `EstVrai` supposait « coché » quand une clé manque ; `AutoBlock` valant faux par défaut
dans le service, une variante prend le défaut réel. Le message d enregistrement distingue désormais service
arrêté et service injoignable, et s efface quand on bascule le service — il décrivait sinon un état périmé,
ce qui a fait croire un moment à une notification en échec alors que les trois services étaient simplement
arrêtés.

**Le rechargement à chaud** (`ServiceReload`) parle le protocole des clients des modules : octets bruts,
lecture jusqu à la fermeture, 2 s pour se connecter et 12 s pour la réponse, durée journalisée. Mesuré sur
la machine : 47 à 62 ms, huit essais sur huit.

**Langues** : huit phrases ajoutées en `fr-FR` et `en-GB`, dont les six libellés des coches. Ceux-ci
manquaient dans les deux fichiers alors que NetMonitor.UI les emploie mot pour mot : ses coches sont
désormais traduites aussi.

### Session 2026-11-24 — page des serveurs Android

**Carte « TOP IPs » retirée** de la page NetMonitor : sur un écran de téléphone, elle prenait la place des
informations utiles sans rien apprendre qu'une liste de blocages ne dise déjà. Le code du modèle suit
(`TopIps`, `HasTopIps`, `NetTopIpItem`). L'API du service continue de publier `topIps` : la page web s'en
sert.

**La sélection orange ne venait pas du XAML.** Sur Android, le `CollectionView` dessine sa propre
surbrillance au niveau natif, avec la couleur du système — orange sur certains appareils — qu'aucun état
visuel ne peut neutraliser. La sélection native est donc désactivée (`SelectionMode=None`) et l'état porté
par le modèle : `IsSelected` sur `ServerItemViewModel`, un `DataTrigger` sur le `Border`. Le serveur retenu
se signale par un **relief** — bordure d'accent de 2 px, ombre portée bleutée — et non par un aplat.

**Le violet du gabarit, éliminé à trois niveaux.**

- `Shell.TitleColor` valait `#9880e5` en thème sombre, et le magenta `#D600AA` servait aux onglets en thème
  clair. Cette couleur peint aussi les titres des pages de chaque service, qui se contentent de définir
  leur `Title`. Le style du Shell est maintenant fixe (`#14212B` / `#4CC2FF`), sans dépendance au thème
- la couleur d'accent de l'application (`Primary`) et `colorAccent` Android passent au bleu `#4CC2FF` ;
  `PrimaryDark`, fond des boutons en thème sombre, devient `#1E3A4D` pour garder le texte clair lisible
- la barre système Android (`colorPrimary`) abandonne `#512BD4` pour les teintes du fond de page

**Fond de page** : dégradé sombre bleuté au lieu du gris uniforme, en harmonie avec l'accent.

**Versions** : *(résolu le 2026-11-24)* le tag `v3.0.10` avait été posé sur `e5c128b`, avant ces corrections ;
il a été reporté sur `955feca` puis publié en version 3.0.10.

### Session 2026-11-24 — surcharges d'E/S visibles dans les clients

**Requêtes ou débit : la confusion était dans le message.**

- l'alerte annonçait un pourcentage d'occupation et deux débits, alors que ce sont les **requêtes** qui
  saturent un disque. Un disque peut être à genoux en échangeant quelques centaines de kilo-octets par
  seconde, s'il s'agit de milliers de petites E/S
- deux compteurs ajoutés (`DiskReadsPerSec`, `DiskWritesPerSec`) ; message et mail présentent désormais
  les requêtes, la file d'attente, puis le débit — présenté comme une conséquence
- cas réel : une base SQLite mal en point, 588 % d'occupation pour 0,2 Mo/s
- `PercentDiskTime` **n'est pas borné à 100 %** : sa valeur élevée est parlante, elle n'est pas plafonnée,
  et le libellé devient « temps d'occupation »

**Les alertes remontent enfin dans les clients.**

- `WorstSeverity` ignorait les E/S : ni l'icône du Tray ni celle d'Android ne changeaient. C'est la cause
  du silence côté clients alors que le mail partait
- `LastIo` conserve le relevé, comme `LastDisks` et `LastSmart` ; `/api/summary` et `/api/detail`
  publient la catégorie `DiskIo` ; nouvelle commande IPC `get-io`, seuils exposés dans `get-config`
- Tray : interroge `get-io`, ajoute le problème à la liste, libellé « Disque »
- Android : `ProblemKind.DiskIo`, libellé « Disque (E/S) », et traduction des catégories techniques
- seul le relevé courant compte : une surcharge passée ne laisse pas l'icône bloquée en alerte

**Icônes.**

- `romok.png` et `hdd-critical.png`, copiées du client de configuration, remplacent `warning.png` et
  `critical.png` : RomMonitor ne surveille que des disques, l'icône le dit maintenant
- côté Android, `hdd_critical` pour la variante critique

**Non modifié volontairement** : le filtre des lecteurs réseau. `I:` d'un serveur est un partage
`\\192.168.1.19\medias 3`, et sa valeur aberrante venait d'un disque réellement saturé, pas d'un défaut de
mesure.

### Session 2026-11-23 — filtres, finitions graphiques, release 3.0.9

**Filtres et analyse des blocages.**

- filtres par type, sévérité et origine sur le tableau des IP bloquées, dans l'interface Windows et sur
  la page web, avec compteur de lignes visibles
- bouton « Réanalyser les blocages » dans les deux interfaces : recalcule sévérité et origine avec la
  blacklist du moment, signale les blocages qui ne seraient plus décidés, et ne débloque rien sans
  confirmation
- l'origine d'une IP est conservée au moment du blocage : elle était perdue, d'où des lignes vides dans
  le tableau alors que l'intrusion l'indiquait
- **piège des traits de tableau** : le trait posé sur la ligne est recouvert par le fond opaque des
  cellules ; il doit être porté par la cellule, et dans la teinte du tableau

**Apparence.**

- **boutons** : bordure de trois points, puis fond dessiné **sous** le contour — un seul `Border` arrondit
  le fond à rayon moins épaisseur et laisse un liseré du fond de fenêtre dans les angles. Corrigé dans les
  six projets, y compris les gabarits nommés dont les déclencheurs visaient le `Border`
- **`TemplateBinding` rétabli** : mon script d'épaississement avait figé `BorderThickness` en dur dans les
  gabarits, rendant tout réglage par bouton inopérant — d'où un correctif qui semblait sans effet
- survol des boutons ordinaires en gris au lieu du bleu, qui les confondait avec les boutons d'action
- bouton « i » recentré : un `ContentPresenter` centre la ligne de texte, pas le glyphe ; rendu en niveaux
  de gris pour éviter les franges du ClearType sur 22 px
- en-têtes de tableaux plus contrastés en thème clair ; ligne du tableau rouge rosie
- **Tray** : la fenêtre des serveurs reprend les ressources du client de configuration, barre de
  défilement comprise. Le client reste autonome — aucune lecture de `theme-ui.config`

**Page web.**

- bouton « Restaurer les règles à l'origine » retiré : action trop lourde pour une page consultée à
  distance, elle reste dans l'interface Windows
- bouton « Réanalyser les blocages » ajouté ; colonne Origine de l'historique à largeur fixe

**Installation.**

- quatorze mégaoctets de natives Linux, macOS et Android retirés : `SystemMonitor.Service` publiait les
  bibliothèques de toutes les plateformes. `RuntimeIdentifier` `win-x64` **avec** `SelfContained=false`,
  faute de quoi .NET 6+ bascule en publication autonome et ajoute 150 Mo
- assemblys satellites limités à `fr;en;de;de-DE;es;es-ES` via `Directory.Build.props` : dix-huit fichiers
  de ressources deviennent quatre. Les variantes régionales sont indispensables, DiskInfoToolkit ne
  publiant que `de-DE` et `es-ES`
- installeur : nettoyage des runtimes étrangers, des dossiers de culture abandonnés (dont `zh-Hant`, que
  TaskScheduler publie sous ce nom et non `zh-CN`), et des `WinDivert*.old`
- **ne pas supprimer le dossier `runtimes` entier** : `win` et `win-x64` portent les bibliothèques .NET
  des services et le pilote WinDivert

**Release 3.0.9** : installeur 3.0.9.0 (110,5 Mo, contre 115,9 pour la 3.0.8) et APK `versionCode 30009`.

### Session 2026-11-23 — hygiène : encodages, ancien projet, branche morte

**Accents détruits dans quatre fichiers.**

- même signature partout : le caractère de substitution `U+FFFD` (`EF BF BD`), trace d'une conversion
  d'encodage ratée où chaque octet accentué a été remplacé
- touchés : `MCEMonitor.UI/Partage/EmailSender.cs`, `MCEMonitorClient.Service/Services/PollingEngine.cs`,
  `RomMonitor.UI/App.xaml.cs`, `SystemMonitor.UI/App.xaml.cs`
- deux messages affichés à l'utilisateur étaient concernés (« RomMonitor.UI est déjà au premier plan. »,
  son équivalent SystemMonitor, « Instance déjà active »), ainsi que trois messages de journal de
  PollingEngine
- **piège évité** : PowerShell lit un fichier sans BOM en Windows-1252 et réencode les accents déjà
  corrects en double encodage (`Durée` devient `DurÃ©e`). Un premier script a abîmé les fichiers, vus aux
  octets (`c3 83 c2 a9` au lieu de `c3 a9`), restaurés depuis Git et refaits avec bun/Node

**Six `EmailSender.cs` convertis de Windows-1252 vers UTF-8.**

- MediaMonitor.Core, NetMonitor, RomMonitor, SystemMonitor, StopMonitor, WakeMonitor : ils s'affichaient
  mal dans tout éditeur réglé sur UTF-8, et le mélange d'encodages finit toujours par coûter des accents
- conversion par décodage explicite `windows-1252`, sans BOM, fins de ligne inchangées
- contrôles : nombre de caractères identique, nombre de lignes identique, UTF-8 valide après écriture,
  34 lignes modifiées et aucune autre
- **piège évité** : ces fichiers contiennent l'octet `0x96`, tiret demi-cadratin en windows-1252 mais
  caractère de contrôle en latin-1. Un décodage latin-1 aurait glissé un caractère invisible dans les
  sujets d'email
- le nom d'affichage de MCEMonitor.UI est aligné sur les autres modules : `MCEMonitor – MACHINE`

**`MCEMonitor.old` supprimé.**

- l'ancien projet WinForms, 49 fichiers, était inerte depuis la bascule 3.0.0 : absent de la solution,
  de `build.bat` et de l'installeur, aucune référence nulle part
- supprimé deux jours avant la date prévue, la 3.0.8 ayant fait ses preuves entre-temps
- rien n'est perdu : le renommage s'est fait au commit `3fde0e1`, donc
  - `git show 3fde0e1^:MCEMonitor/MainForm.cs` pour lire un fichier
  - `git checkout 3fde0e1^ -- MCEMonitor` pour restaurer le dossier complet
- solution recompilée après suppression : 0 erreur

**Branche distante `refactor/decompose-webserver` supprimée.**

- reliquat d'un essai de découpage du serveur web, dernier commit « Revert » du 07/09/2026
- entièrement contenue dans `main` : aucun commit en avance, 548 commits de retard. Branche morte

### Session 2026-11-22 — Threat intelligence et audit des réglages NetMonitor

**Threat intelligence : deux réglages sans effet et une liste qui ne se mettait pas à jour.**

- le niveau IPsum (1–6) saisi dans l'interface était enregistré, transmis et relu, mais
  `ThreatIntelService` était construit sans paramètre et son URL pointait sur `levels/3.txt` en dur :
  changer le niveau ne faisait rien
- la date de dernière mise à jour n'était **jamais** écrite : l'interface affichait « Dernière MAJ :
  inconnue » à perpétuité (`BlacklistLastUpdate` restait à `0001-01-01`)
- le minuteur tirait une fois par 24 h. Si le réseau n'était pas prêt au démarrage du service, si la
  machine sortait de veille ou revenait d'un arrêt, **rien ne réessayait avant le lendemain** — le cas
  le plus fréquent, et le plus silencieux
- désormais : vérification toutes les 15 min, téléchargement seulement si dû (cache absent, niveau
  différent de celui du cache, ou liste de plus de 24 h), date enregistrée après succès. Le cache porte
  son niveau en première ligne ; un verrou évite deux téléchargements simultanés
- la provenance, pour mémoire : liste publique IPsum (`stamparm/ipsum`), niveau 3 = IP signalées par au
  moins 3 sources indépendantes, fusionnée avec `blacklist.txt` (manuelle)

**Audit des réglages : quatre incohérences, toutes corrigées.**

- `IgnoreSearchScanners` et `IgnoredProcesses` ne servaient à rien : déclarés, persistés, transmis à
  l'interface pour le premier, remplis de 26 processus pour le second, mais lus par aucun code. Leur
  suppression nettoie aussi `NetMonitor.config` au prochain enregistrement
- `AutoBlockSubnet` devient `BlockKnownScanners` : le réglage bloque les scanners connus (Shodan,
  Censys…), pas des plages entières. L'ancienne clé reste lue, la nouvelle prime quel que soit l'ordre
  des lignes du fichier
- le GeoIP (activation, fournisseur, reverse DNS) est rechargé à chaud ; l'ancien objet n'est pas
  libéré, des résolutions pouvant être en vol
- le message de confirmation ne promet plus un rechargement complet : il liste ce qui s'applique à
  chaud et rappelle que la surveillance des processus de confiance demande un redémarrage

**Réanalyse des blocages existants.**

- bouton « ♻ Réanalyser les blocages » dans la barre du tableau des IP bloquées, message IPC
  `reevaluate-blocked`, rapport détaillé (analysées / reclassées / obsolètes / overrides manuels)
- critère d'obsolescence : l'IP **n'est plus blacklistée** et sa sévérité recalculée ne déclencherait
  plus le blocage automatique avec les réglages en vigueur
- **rien n'est débloqué sans accord** : l'interface affiche le bilan, liste les IP concernées (10 au plus
  dans la boîte de dialogue) et demande confirmation
- garde-fous : on ne juge l'obsolescence que si `AutoBlock` est actif, sinon tous les blocages sont
  volontaires ; une IP encore blacklistée reste légitime quel que soit le seuil ; les sévérités forcées
  à la main sont préservées et comptées à part
- premier passage réel : 60 IP analysées, 37 origines récupérées (`Unknown` → `Blacklist`), 0 obsolète.
  Les deux IP sorties de la liste sont classées Crawler et `BlockCrawlers=true` : elles seraient encore
  bloquées aujourd'hui, donc à juste titre conservées
- `ReevaluateAllBlockedIps()` est conservée pour ses trois appelants (restauration des patterns via IPC
  et web, migration au démarrage) et délègue à `ReanalyzeBlockedIps()`, qui renvoie le rapport

**Piège d'automatisation rencontré, à retenir.**

- les clics en coordonnées partent vers la **fenêtre au premier plan**, pas vers la cible ; les captures,
  elles, photographient la fenêtre même en arrière-plan. Des clics ont ainsi atterri dans la fenêtre de
  conversation au lieu de l'application testée, en donnant l'illusion que les boutons ne répondaient pas
- vérifier `GetForegroundWindow` avant tout clic en coordonnées, ou faire cliquer l'utilisateur

### Session 2026-11-22 — thème clair pour les cinq interfaces

**Objectif** : proposer un thème clair à côté du thème sombre, dans MCEMonitor et les quatre modules,
sans rien changer au sombre existant.

**Architecture retenue**, identique dans les cinq interfaces :

- `Themes/Sombre.xaml` et `Themes/Clair.xaml` ne contiennent que des `SolidColorBrush` — mêmes clés
  de part et d'autre — et `Themes/Styles.xaml` porte les styles, qui ne citent jamais une couleur en dur
- `GestionnaireTheme.cs` lit `C:\ProgramData\MCEMonitor\theme-ui.config` au démarrage et fusionne le
  dictionnaire correspondant, puis les styles. Absence ou valeur inconnue → sombre
- `App.xaml` ne déclare plus rien : le chargement se fait dans `OnStartup`, avant la création de la fenêtre
- le bouton « Changer de thème » écrit le fichier puis **propose un redémarrage automatique**
  (`App.LibererInstanceUnique()` avant la relance, sinon la nouvelle instance bute sur le mutex)
- **Le thème s'applique au démarrage, pas à chaud** : les cinq interfaces totalisent plus de 5 000 lignes
  de XAML qui utilisent `StaticResource`. Passer en `DynamicResource` partout fragiliserait l'ensemble
  pour un gain nul — le redémarrage est proposé à la place
- `theme-ui.config` est **distinct** de `theme.config`, vestige WinForms Krypton (`SparkleBlueDarkMode`),
  laissé tel quel

**Clés ajoutées pour le thème clair** (mêmes noms dans les cinq interfaces) :

- `AccentBascule` (interrupteurs), `PanelBackground` (#333A8DFF), `FondZoneLog`, `TraitTableau`
- `BoutonRougeFond` / `BoutonRougeBordure` / `BoutonRougeTexte` et l'équivalent vert : en clair, un fond
  rouge plein est trop lourd, les boutons de NetMonitor passent en fond neutre cerclé de la couleur
- `TeinteIntrusion` / `TeinteInterception` / `TeinteAudit`, `Ligne*`, `Entete*` : les tableaux colorés
  restent colorés, mais en pastel
- `TraitIntrusion` et, pour l'audit, la réutilisation de `BordureAuditClaire`

**Couleurs sémantiques préservées** : sévérités, badges, détecteurs, catégories de médias (17 couleurs),
échelle de la carte du monde gardent exactement les mêmes teintes dans les deux thèmes. Le thème clair
change le fond, pas le sens.

**Réglages esthétiques au cas par cas** : boutons de barre de titre en `DynamicResource Texte` (4 modules),
journal du test SMTP masqué au repos, en-têtes d'onglet colorés (rose intrusions, bleu interceptions, vert
audit), grille Connexions et Appareils de confiance en gris `#D4D4D4`, `GridLinesVisibility="None"` sur le
style implicite du `DataGrid`, jauges de SystemMonitor en `Accent`, boutons violet et rouge de MediaMonitor
neutralisés avec survols.

**Piège des traits de tableau, rencontré sur les trois tableaux colorés.**

- le trait horizontal posé sur la **ligne** ne s'affiche jamais : le fond opaque des cellules le recouvre.
  Il doit être porté par la **cellule** (`BorderThickness="0,0,1,1"`), jamais par les deux
- conséquence directe : le trait de la ligne doit être neutralisé, sinon on croit à un doublon
- et la couleur compte autant que la présence : en sombre, le gris commun `#3C3C3C` sur un fond rouge très
  sombre ne se voit pas ; il faut une teinte de la famille du tableau
- valable pour les trois tableaux colorés de NetMonitor (intrusions, interceptions, audit)

**MediaMonitor : deux oublis corrigés après coup.**

- la ligne sélectionnée prenait `Accent` en plein (`#0F6CBD` en clair) sur toute sa largeur : trop de
  bleu. Deux clés `SelectionFond` / `SelectionTexte` le remplacent dans les sept endroits concernés
  (cellules, lignes de liste déroulante, cellules de type de média, bouton au clic). En sombre, les
  valeurs sont celles de l'accent d'origine : aucune régression
- le survol du bouton « i » gardait l'accent plein sous un texte noir, donc illisible en clair : il
  prend la teinte de sélection, avec une bordure d'accent pour rester distinct du fond au repos
- `InfoPopupWindow.xaml` n'avait jamais été thémée : fond `#1A1A1A`, libellés `#42A5F5`, titre
  `#B4B4B4`, boutons `#2D2D30` — tout en dur sur 264 lignes. Elle passe entièrement par les clés,
  avec l'opacité de son image de fond ramenée à 0,08 en clair
- écarts assumés en sombre : fond de la popup `#1A1A1A` → `#1E1E1E` (la valeur du thème), boutons
  `#2D2D30` → `#252526`, libellés `#42A5F5` → `#4CC2FF`

**Vérification de la popup sans données réelles.**

- l'instance de contrôle tourne sans élévation : elle n'obtient rien du service et les tableaux
  restent vides, donc aucune popup à ouvrir
- deux lignes de démonstration injectées temporairement dans `_items`, et un appel direct à
  `InfoPopupWindow(...).ShowDialog()` dans le minuteur de démonstration : c'est ce qui a permis de
  voir le rendu réel dans les deux thèmes. Tout a été retiré ensuite (`grep TEMPORAIRE` → 0)
- **le clic sur « i » n'ouvre rien avec des données factices, et ce n'est pas un bug** : le bouton
  dépend d'un filtrage par nom et par type (film, série, audio…), que des lignes inventées ne
  satisfont pas

**Release 3.0.8 « Thème clair »** : installeur 3.0.8.0 et APK (`versionCode 30008`), tag `v3.0.8`,
release marquée Latest. Le tag intermédiaire `v3.0.7`, qui n'a mené à aucune publication, a été retiré
en local et sur le dépôt.

### Session 2026-11-22 — client en WPF, courbes CPU par processus

**Le client de configuration passe entièrement en WPF** (`MCEMonitorClient`).

- `MCEMonitorClient.Config` : fenêtre principale au gabarit MCEMonitor (900 × 680, non redimensionnable),
  dialogue d'ajout / modification d'un serveur avec test de connexion sur `/api/summary`, actions
  ajouter / modifier / supprimer / exporter / importer, section Service et Tray, options
- `MCEMonitorClient.Tray` : popup des serveurs réécrit (`FenetreServeurs.xaml`). Le projet reste un
  exécutable WinForms pour le `NotifyIcon` et passe en `UseWPF` pour héberger la fenêtre
- `App.xaml` reprend intégralement la palette de `MCEMonitor.UI` : c'est ce qui garantit le même style
- Anciens fichiers supprimés (2 245 lignes) ; ils restent dans l'historique Git
- Mode de contrôle `VERIF` : mutex et pipe distincts, pour tester à côté de l'exécutable livré, qui est élevé
- **Constat de méthode** : ce client ne se teste qu'en version élevée. Sans élévation, l'écriture dans
  `C:\ProgramData\MCEMonitor` échoue et le pipe du service est refusé aux processus de moindre intégrité

**Courbes CPU par processus** (SystemMonitor).

- `ProcessCpuTracker` mesure l'usage par **écart de `TotalProcessorTime`** entre deux relevés, agrégé
  par nom. `TopProcessesCollector` ne convenait pas : il échantillonne pendant une seconde entière
- jusqu'à cinq séries au-dessus de 10 %, courbe globale en gras, légende avec la charge courante
- un processus repassé sous le seuil disparaît ; les séries sont alignées à droite sur l'échelle de
  temps de l'historique global
- après cinq minutes continues, entrée d'historique `info` / `ProcessHigh` **avec la courbe enregistrée**
  (~1,5 Ko). Double-clic dans l'historique → aperçu (période, durée, pic, dernière valeur, courbe)
- seuil, plafond de cinq et durée de cinq minutes sont des constantes du service

**Journal et notifications de SystemMonitor.**

- seuils en vigueur au démarrage, une ligne au début et à la fin de la chauffe (au lieu de dix-huit),
  transitions `[ÉTAT]`, problèmes apparus et résolus, entrées et sorties de suivi des processus
- la durée de chauffe était incohérente : 90 s réels, 60 s au journal, 90 s au commentaire. Une seule
  définition désormais
- l'API publie un état `warmup` pendant la chauffe ; les clients l'ignorent et ne notifient pas
- `GetProblems()` ne publie plus rien pendant la chauffe : le journal annonçait un problème critique
  alors que les seuils étaient suspendus
- la reconnexion prime sur l'icône du problème en cours (Windows et Android) ; un serveur qui revenait
  avec une surcharge affichait `cpu-overload.png` sur une notification de reconnexion

**Parité WinForms rétablie — deux régressions signalées.**

- les boutons « Ouvrir MediaMonitor / RomMonitor / SystemMonitor / NetMonitor » ne lançaient plus le
  Tray de leur module, seulement le service
- les boutons « Automatique » ne recréaient plus la tâche `ONLOGON` du Tray, jamais recréée depuis la
  bascule
- **Un Tray ne peut pas être lancé par son service**, qui tourne en session 0 (SYSTEM) sans bureau :
  il est lancé par l'interface, et la tâche `ONLOGON` couvre le démarrage de session. Le Tray attend
  déjà son service puis se ferme s'il n'arrive pas
- audit complet de parité : 31 opérations sur tâches, IPC, processus lancés, 60 gestionnaires —
  aucune autre régression trouvée

**Release 3.0.6 « WPF Only »** : installeur et APK, notes reprenant tout l'historique 3.x, page 3.0.4 retirée.

### Session 2026-11-22 — surcharge disque, journal de MCEMonitor, parité WPF

**RomMonitor surveille désormais la surcharge de lecture / écriture.**

- `DiskIoChecker` interroge WMI (`Win32_PerfFormattedData_PerfDisk_LogicalDisk`) : taux d'occupation,
  débits lecture/écriture, file d'attente, par lecteur (`_Total` et `HarddiskVolume*` écartés)
- Deux alertes (`DiskIoHigh`, `DiskIoCritical`) déclenchées après **6 relevés consécutifs** au-dessus de
  80 % (une minute de charge continue), avec envoi de mail ; cinq réglages exposés dans les deux UI
- Onglet Configuration de RomMonitor.UI séparé en deux colonnes : « Indices de capacité » et
  « Indices de charge »

**MCEMonitor écrit son propre journal** (`%ProgramData%\MCEMonitor\Logs\MCEMonitor.log`) :
ticket de session, état des sept tâches planifiées au démarrage, contrôle SMTP et déverrouillage des
onglets, tous les clics et changements d'onglet, réglages On/Off et des modules, exceptions non gérées.
Le fichier est vidé à chaque ouverture ; une session qui ne finit pas par « Fermeture » a été interrompue.

**Mise en veille programmée** : elle ne dépend plus de l'envoi du mail. Une connexion SMTP bloquée en
`CloseWait` empêchait la tâche d'atteindre `SetSuspendState` ; le mail part maintenant en tâche de fond
bornée à 20 s, et l'attente vise l'heure cible absolue. Timeout SMTP à 15 s.

**Parité WinForms → WPF rétablie** : les deux appels `...IpcClient.ReloadConfigAsync` de l'ancienne
interface (RomMonitor, SystemMonitor) avaient été perdus, ainsi que la reprise du mode (veille/arrêt)
depuis la tâche planifiée. `ServiceReload.cs` notifie désormais RomMonitor, SystemMonitor et NetMonitor
après chaque enregistrement de réglages ; les deux issues sont journalisées.

**Traductions complétées** : 15 clés manquaient pour la surcharge disque et les messages de
`ServiceReload`. Le repli du `LanguageManager` les affichait en français, y compris en anglais —
d'où l'ajout d'une règle de contrôle des chaînes traduisibles.

---

### Session 2026-11-21 — bascule de l'interface vers WPF (3.0.0)

**L'interface WinForms Krypton est remplacée par un projet WPF. Tag `v3.0.0`.**

- Nouveau projet **`MCEMonitor.UI`** : 9 onglets, 2 fenêtres secondaires (MAC autorisées, confirmation), style MyAutoDNS — coins arrondis, ombre, fond commun aux modules
- **`MediaMonitor.UI` gère désormais ses exceptions** : trois gestionnaires et `MediaMonitor.UI.crash.log`, comme les UI NetMonitor, RomMonitor et SystemMonitor
  - Le filtre « bruit Mapsui » de NetMonitor n'a pas été repris : ce module n'utilise pas de carte
- Modules masqués tant que l'envoi d'emails n'est pas opérationnel (contrôle SMTP au démarrage et à chaque enregistrement)
- Mode `--run-scheduled` porté dans l'application WPF : l'arrêt programmé exécute réellement l'action
- Boutons de test SMTP de StopMonitor et WakeMonitor : envoi réel
- Traductions : 92 libellés XAML (dont les 9 en-têtes d'onglets), 49 clés ajoutées en `fr-FR` et `en-GB`
- Correctifs : encodage CP850 non enregistré (toutes les tâches planifiées échouaient), icône de l'installeur pointant vers le dossier archivé
- Bascule : ancien projet en `MCEMonitor.old`, logique copiée dans `MCEMonitor.UI\Partage\`, `build.bat` publie le nouveau projet, exécutable toujours nommé `MCEMonitor.exe`

---

### Session 2026-11-21 — chiffrement DPAPI du mot de passe SMTP, release 2.3.10

**Le mot de passe SMTP n'est plus stocké en clair. Publication de la 2.3.10.**

#### Sécurité — chiffrement au repos

- [x] **Constat** : `email.config` contenait `Password=<clair>`, lisible par tout compte local (`BUILTIN\Utilisateurs : Read`). Aucun chiffrement nulle part dans la solution (ni DPAPI, ni AES)
- [x] **Chiffrement DPAPI** (`ProtectedData.Protect`, **portée `LocalMachine`**, Base64) autour de la clé `PasswordEnc`
  - `LocalMachine` est indispensable : l'UI tourne en administrateur, les services en SYSTEM — `CurrentUser` rendrait la valeur illisible pour l'un des deux
  - Une **entropie applicative commune** `MCEMonitor.email.v1` est utilisée dans les sept copies : sans elle, un programme quelconque pourrait déchiffrer ; avec une entropie divergente, un module ne relirait pas ce qu'un autre a écrit
- [x] **Sept modules traités** : quatre écrivent (`MCEMonitor`, `MediaMonitor.Core`, `StopMonitor`, `WakeMonitor`), trois lisent seulement (`NetMonitor.Service`, `RomMonitor.Service`, `SystemMonitor.Service`)
- [x] **Rétrocompatibilité** : `Password=` reste lu tant qu'aucune valeur chiffrée n'existe ; le premier enregistrement depuis l'UI réécrit le fichier en forme chiffrée. Aucune intervention manuelle
- [x] **Paquet `System.Security.Cryptography.ProtectedData` 8.0.0** ajouté aux sept projets
- [x] **Modèle de référence** : `MyAutoDNS/MyAutoDNS.Core/ConfigurationEmail.cs`, repris tel quel (entropie, portée, écriture atomique)
- [x] **Vérifié** : les sept projets compilent sans avertissement ; le fichier est bien chiffré après enregistrement ; le test d'envoi depuis l'UI fonctionne
  - **Reste à confirmer** : un envoi déclenché par un service (SYSTEM) — c'est le cas qui validerait la portée DPAPI

#### Encodages

- [x] `RomMonitor.Service/EmailConfig.cs` et `SystemMonitor.Service/EmailConfig.cs` étaient en CP1252 → convertis en UTF-8
- [x] Les sept `EmailConfig.cs` alignés sur `charset = utf-8-bom` de `.editorconfig`

#### Vérifications faites

- [x] **Aucun mot de passe journalisé** : vérifié dans les sept modules, aucune instruction de log ne mentionne `Password` (les occurrences sont des libellés d'interface)
- [x] **Client Android** : les identifiants sont stockés dans `SecureStorage` et retirés du JSON ✔
- [x] **Client Windows** : corrigé le 2026-11-21 — les quinze mots de passe sont désormais chiffrés DPAPI (voir la sous-section suivante)
- **`adb logcat`** : non vérifié — nécessite un appareil, et le client Android est en pause

#### i18n — clés mortes

- [x] **Six clés `Tab.*` supprimées** de `fr-FR.json` et `en-GB.json` : `Tab.Email`, `Tab.MediaMonitor`, `Tab.WakeMonitor`, `Tab.StopMonitor`, `Tab.OnOff`, `Tab.About`
  - Aucune n'était référencée : le Designer de `MainForm` appelle `Get("Email")`, `Get("OnOff")`, `Get("À propos")`, sans préfixe
  - Autotrad ne les recréera pas : il ne collecte que les clés présentes dans le code

#### Client Windows — mots de passe serveurs chiffrés

- [x] **`ServerEntry`** : `Password` passe en `[JsonIgnore]` (jamais sérialisé) ; `PasswordLegacy` mappe l'ancien champ `password` pour migrer sans intervention ; `PasswordEnc` devient la seule forme écrite
- [x] **`ServerConfigStore`** (Config et Service) : chiffrement avant écriture, déchiffrement à la lecture, repli sur l'ancienne valeur en clair
- [x] **Portée `LocalMachine`** : le fichier est écrit par l'interface (compte utilisateur) et relu par le service, qui tourne en **SYSTEM** (`/RU SYSTEM` confirmé dans `TaskSchedulerHelper`)
- [x] **Entropie `MCEMonitor.client.v1`**, identique dans les deux projets
- [x] **Paquet `ProtectedData`** ajouté aux deux projets ; les quatre fichiers, en CP1252, convertis en UTF-8 avec BOM
- [x] **Vérifié sur la machine** : après enregistrement depuis la Config, `MCEMonitorClient.config` contient **0 `password` renseigné, 15 vides, 15 `passwordEnc`**
  - **Reste à confirmer** : le service client (SYSTEM) doit continuer à interroger les serveurs — même contrôle que pour le SMTP
- Note : `MCEMonitorClient.Tray` possède des copies de `ServerEntry` et `ServerConfigStore` **qu'il n'utilise jamais** (il passe par l'IPC). Code mort à nettoyer, et ce sont les copies qui contiendraient encore un `Password` sérialisable

#### build.bat — version laissée à Git

- [x] **Bloc d'auto-tag supprimé** : il créait et poussait un tag `vX.Y.(Z+1)` au-delà de 100 commits depuis le dernier tag. Les tags sont désormais créés volontairement, à la publication. Les 21 `publish` sont intacts
- **Précision** : ce bloc n'était pas la cause du passage en 2.3.11. C'est GitVersion (`ContinuousDelivery`) : tout commit postérieur au tag `v2.3.10` fait porter au build suivant la version 2.3.11
- **Piste non retenue** : épingler `-p:Version=` sur le dernier tag dans `build.bat`, pour n'avoir aucune dérive entre deux releases. Christophe a préféré ne rien changer de plus

#### Distribution

- [x] **Tag `v2.3.10`** créé sur le commit du chiffrement, puis poussé
- [x] **Installeur `MCEMonitorSetup-2.3.10.0.exe`** compilé (120 Mo) et publié
- [x] **APK en 2.3.10 / versionCode 20310** : la version est calculée depuis le tag Git, plus figée à 1.0. Vérifié dans le manifeste binaire de l'APK — sa taille étant identique à la 2.3.9, seule cette lecture prouvait la version
- [x] **Release `v2.3.10`** publiée avec l'installeur, l'APK et `Autotrad.exe`. La `2.3.9` est conservée volontairement (retour arrière possible sur un changement de format de fichier)
- [x] **Dépôt rendu découvrable** : 20 topics (monitoring, homelab, self-hosted, intrusion-detection, windivert, dvbviewer, csharp, wpf…), homepage liée vers le site GitHub Pages, description inchangée

### Session 2026-11-19 / 20 — i18n complet, barres de titre WPF, releases

**Chantier d'internationalisation terminé, harmonisation visuelle des fenêtres, remise à plat des releases GitHub.**

#### i18n — traduction complète du code

- [x] **C#** : 94 chaînes passées à `LanguageManager.Get(...) ?? "..."` — 7 fichiers (MCEMonitor, MCEMonitorClient.Config, MCEMonitorClient.Tray, MediaMonitor.UI, plus les trois UI NetMonitor / SystemMonitor / RomMonitor)
- [x] **XAML NetMonitor** : 160 chaînes dans 5 fenêtres ; `xmlns:loc` ajouté aux 4 fenêtres qui ne le déclaraient pas
- [x] **XAML — clés courtes** : 26 clés `Net.*` créées pour les chaînes contenant une apostrophe (ni la syntaxe XAML ni le parseur d'Autotrad ne les acceptent), avec entrées dans `fr-FR.json` **et** `en-GB.json`
- [x] **HTML** : 68 textes dans `NetPage.html`, `Charts.html`, `Map.html` — y compris dans les blocs `<script>` (descriptions des cartes, `alert` / `confirm` / `prompt`)
- [x] **Pages HTML construites en C#** : login des 4 modules (9 + 5 + 5 + 5 textes), 9 messages d'erreur du login NetMonitor, « Historique effacé » de MediaMonitor via `HTMLTranslator`
- [x] **Trays** : `LanguageManager` branché dans les 4 projets (référence projet + `Load()` au démarrage depuis `language.config`), menus, popups et dialogues traduits
- [x] **Clé morte `"jours"`** (minuscules) supprimée des deux JSON. Les variantes `ERREUR :` et `STATISTIQUES AVANCÉES` sont légitimes : le `Dictionary` est sensible à la casse, les deux sont réellement appelées
- [x] **Piège documenté** : une extension `{loc:Tr …}` n'est résolue que si elle occupe **toute** la valeur de l'attribut. Trois endroits affichaient leur balise en clair (`✖ {loc:Tr 'Annuler'}` et deux textes d'aide `ℹ`) → corrigés par un `StackPanel` pour le bouton et des `<Run>` pour les textes

#### NetMonitor — processus bloqués et pare-feu

- [x] **Doublons de processus** : `BlockProcess` ajoutait une entrée à chaque blocage → met désormais à jour l'entrée existante (identité = `ProcessPath`, comme `UnblockProcess`)
- [x] **Plantage de la page web** : `WebHandler` et `IpcCommandHandler` indexaient un dictionnaire par `b.Ip`, qui vaut le **nom du processus** pour les entrées `IsProcess` → `GroupBy` + entrée la plus récente (symptôme : `An item with the same key has already been added. Key: SyncLive`)
- [x] **`LoadBlockedIps`** déduplique les fichiers existants et les réécrit
- [x] **`SyncProcessRules`** : rétablit au démarrage les règles de processus manquantes (après un vidage manuel des règles du pare-feu, par exemple)
- [x] **`SyncFirewallRules`** n'accepte plus que de vraies adresses IP : un nom de processus dans la liste faisait échouer tout un bloc netsh

#### Sécurité des interfaces web

- [x] **Cookies qualifiés par le port** sur les 4 modules (`netmon_session_14003`, `netmon_trusted_device_14003`, `sysmon_session_13003`, …) : deux instances sur le même hôte ne s'écrasent plus mutuellement l'OTP
- [x] **Refus explicite** : `/set-severity` et `/set-origin` renvoient un **409** avec un message traduit quand le moteur refuse ; la page l'affiche dans une alerte au lieu de recharger

#### WPF — barres de titre

- [x] **4 MainWindow + 6 dialogues** : `WindowStyle="None"` + `WindowChrome` (sans `AllowsTransparency`), titre lié à `Window.Title`, boutons Réduire / Agrandir / Fermer, déplacement par l'en-tête, double-clic, coins arrondis via DWM (sans effet sous Windows 10)
- [x] **`Background="Transparent"`** sur la grille d'en-tête : sans lui, seule la zone du titre répondait à la souris et la fenêtre ne se déplaçait que par le coin haut-gauche
- [x] **Style `Button` implicite** ajouté aux 6 dialogues : leurs boutons utilisaient le rendu WPF par défaut (gris système)
- [x] **BOM UTF-8** ajouté aux XAML qui n'en avaient pas (NetMonitor, SystemMonitor)

#### Documentation et distribution

- [x] **README complet** : modules, architecture, prérequis, compilation, installation, emplacements, configuration, interfaces web, clients, i18n, outils annexes, décisions d'architecture, dépannage, licence
- [x] **Build Android** : `BuildAndroid.bat` calcule la version depuis le dernier tag `v…` et l'injecte en `-p:` (`ApplicationDisplayVersion` + versionCode, soit `20309` pour 2.3.9). Les valeurs du csproj restent en repli
- [x] **Releases GitHub consolidées** : `v2.3.9` unique, avec l'installeur, l'APK et `Autotrad.exe`. Les releases `v2.3.7.0`, `AC2.3.7.0` et `v0.2` ont été supprimées avec leurs tags
- [x] **`audit-process.ps1` restauré** : il avait disparu (renommé en `.old`, probablement par Autotrad) et `build.bat` ignorait l'audit silencieusement

#### Décisions actées

- **Client Android** : le préfixe de tag `AC…` est abandonné, un seul numéro de version pour toute la suite
- **Styles WPF dupliqués** : volontaire — les modules doivent rester indépendants, ils ont vocation à devenir des add-ons de MCEMonitor. Pas de dictionnaire de ressources partagé

### Session 2026-11-17 — NetMonitor : page web, Tray, installeur

**Corrections de la session — page web, Tray, installeur.**

#### Page web — cause racine : lecture des formulaires

- [x] **`MiniHttpServer.ReadFormValue()`** : consommait `Request.InputStream` à chaque appel → toute route lisant **deux** champs recevait une chaîne vide pour le second. Symptôme : « Forcer la sévérité » répondait « le service a refusé la modification », avec un journal vide. Le corps est désormais lu une fois et mis en cache par requête (`ConditionalWeakTable`), libéré avec la requête. Corrige aussi `/toggle-whitelist-entry`.

#### Page web — alignements

- [x] **« Tentatives sur IP bloquée »** : `<th>` de la colonne radio manquant (14 en-têtes pour 15 cellules) → tout était décalé d'un cran à partir de la 2ᵉ colonne
- [x] **« Processus en attente d'examen »** : badge Origine déplacé après Sévérité (cohérence avec les 5 autres tableaux) + `colspan` 13 → 14 sur la ligne vide

#### Page web — fonctions manquantes

- [x] **Route `/add-pattern`** : n'existait pas (le JS postait vers une 404, le bouton portait « (futur) »). Alignée sur l'IPC `add-pattern-b64` : `AddPattern` → `ReloadConfig` → `ReclassifyBlockedIpsByPattern`
- [x] **Route `/set-origin`** + bouton **🎯 Forcer l'origine** sur les tableaux « IP bloquées » et « Tentatives », avec modale (6 origines + Auto)
- [x] Mentions « (futur) » retirées des libellés de boutons et du titre de la modale règle
- [x] **Route `/restore-default-patterns`** + section « Zone de danger » dans la page web, avec bouton `↺ Restaurer les règles à l'origine` et confirmation nommant les 5 listes. Séquence alignée sur l'IPC : `RestoreDefaultPatterns` → `ReloadConfig` → `ReevaluateAllBlockedIps`
  - **Reste à valider** : clic réel sur le bouton en web (compilé et déployé, mais jamais exercé)

#### Page web — cache navigateur

- [x] **`SendHtml` / `LoginPages.WriteHtml`** : aucun en-tête de cache → le navigateur servait du JavaScript périmé après chaque compilation. Ajout de `Cache-Control: no-store, no-cache, must-revalidate`, `Pragma`, `Expires`

#### Page web — diagnostic

- [x] Trace `[WEB] {méthode} {chemin} de {IP}` pour toute requête non-GET dans le journal du service (conservée)

#### Tray

- [x] **« Quitter » ne fermait pas l'UI** : `Exit()` ne tuait que les UI lancées depuis le Tray (`_spawnedUiPids`). Une UI ouverte par le menu Démarrer, par `MCEMonitor.exe` ou par une session précédente du Tray survivait. Aligné sur RomMonitor / SystemMonitor / MediaMonitor : `Kill` de toutes les instances par nom. Champ `_spawnedUiPids` supprimé.

#### Appareils de confiance (cookie 30 jours)

- [x] **`SessionStore`** : la liste des appareils de confiance était en mémoire → un arrêt du service obligeait à refaire login + OTP. Persistée dans `%ProgramData%\MCEMonitor\NetMonitor\trusted_devices.json`, chargée une fois au premier accès, écrite de façon atomique (`.tmp` + `File.Move`) après chaque mutation. Les sessions de 15 min et les codes OTP de 5 min restent en mémoire (choix assumé).

#### Installeur

- [x] **Pilote WinDivert** : `WinDivert.dll` + `WinDivert64.sys` exclus de la copie récursive `ProgramData` et déployés par `DeployWinDivert()` (`[Code]`). Comparaison taille/version, test de verrou par renommage (un pilote chargé — état `STOP_PENDING` — ne peut pas être renommé), remplacement des deux fichiers ensemble, restauration en cas d'échec. Plus d'invite « Réessayer / Ignorer / Annuler ».
  - **Reste non testé** : le chemin de remplacement réel (pilote de version différente **et** verrouillé) — à valider lors d'une future montée de version de WinDivert.

#### Sécurité — routes destructives en POST

- [x] **NetMonitor** : `/clear-active`, `/clear-history`, `/clear-audit`, `/clear-blocked-retries` exigent désormais POST ; la page utilise `postAndReload()` au lieu de `window.location.href`. Un GET direct renvoie 404.
- [x] **SystemMonitor** : `/clear-history` en POST ; bouton converti en `fetch POST`. Un GET direct renvoie 404.
- [x] **RomMonitor** : `/clear-history` en POST ; bouton converti en `fetch POST`. Un GET direct renvoie 404.
- [x] **MediaMonitor** : `/purge` et `/clear` passent par un garde-fou `RequirePost()` (son `Router.Map` ne filtre pas les méthodes) ; le lien `<a href="/purge">` devient un `<form method="post">`. Un GET direct renvoie **405**.
  - ⚠ `/clear` n'a aucun appelant connu dans le dépôt : si un outil externe l'appelait en GET, il recevra un 405.
  - **Non testé en runtime** (aucune sauvegarde disponible) — validé par revue de code uniquement.
- **Note d'analyse** : le CSRF inter-site est déjà neutralisé par `SameSite=Strict` sur le cookie de session. Cette correction est de la défense en profondeur (préchargement navigateur, F5 sur URL mémorisée, futur assouplissement de `SameSite`).
- **Audit complet des quatre serveurs web** *(clôturé le 2026-11-17)* : les 8 routes destructives sont en POST. Runtime vérifié pour NetMonitor, SystemMonitor et RomMonitor ; **MediaMonitor validé par revue de code uniquement** (aucune sauvegarde disponible ce jour-là).
- **Restent en GET, volontairement** : `/download`, `/export-pdf`, `/logout`, et toutes les routes de lecture et d'API.

#### Analyse — routes d'export et de rapport *(aucune modification nécessaire, 2026-11-17)*

- **`/export-pdf`** (NetMonitor) : le PDF est généré **en mémoire** (`MemoryStream` + `document.Save`), sans aucune écriture disque, puis renvoyé en `attachment`. Route authentifiée. Le `GET` est le **bon choix** : c'est un téléchargement déclenché par un simple lien `<a href="/export-pdf">`, qu'un `POST` casserait (il faudrait du JavaScript et un blob).
- **`/report`** (MediaMonitor) : rapport HTML construit depuis l'historique, en lecture seule, protégé par session (hors liste `isApiRoute`). Aucun appelant dans le dépôt — route conservée pour un usage manuel.
- **Correction d'une affirmation antérieure** : l'item d'origine prétendait que ces routes « écrivaient un fichier temporaire ». C'est faux, tout se fait en mémoire.

#### Ressources non libérées

- [x] **`ThreatIntelService`** : implémente désormais `IDisposable` (timer, `FileSystemWatcher`, `HttpClient`). `NetMonitorEngine.Stop()` enchaîne `Stop()`, `Dispose()` puis remet à `null`, comme pour `GoogleIpRangeService`.
- **`TrustedScannerService` et `MicrosoftIpRangeService` : items retirés sans correction.** Leur seul champ libérable est un `SemaphoreSlim`, qui ne détient aucune ressource système ici (`AvailableWaitHandle` n'est jamais utilisé). Le libérer n'apporterait rien et provoquerait une `ObjectDisposedException` dans les `finally { ...Release(); }` si une vérification DNS ou un téléchargement était en vol au moment du `Stop`.
  - **Décision 2026-11-17 : ne rien changer.** Si un jour ce code évolue (usage de `AvailableWaitHandle`, ou ajout d'un vrai handle), réévaluer.

#### Nettoyage / vérifications

- [x] **Fichiers `.old`** : vérifié le 2026-11-17, aucun ne subsiste dans l'arborescence → item retiré de la liste des tâches
- [x] **Item « exclusions Defender » retiré** : le blocage de `WinDivert64.sys` a été résolu dans l'installeur (déploiement contrôlé du pilote, plus d'écrasement d'un fichier chargé). Les exclusions ne sont plus nécessaires.

#### Décision — bruit Mapsui (volontairement non corrigé)

- **`NetMonitor.UI.crash.log`** : `System.ObjectDisposedException: The CancellationTokenSource has been disposed.` levée par `Mapsui.Fetcher.DataFetcher` → bug connu de Mapsui 5.1.0 (issue amont #3373), inoffensif : `App.xaml.cs` appelle déjà `SetObserved()`. Le correctif amont n'existe que dans Mapsui 5.2+, qui ne cible plus que .NET 9 pour WPF.
  - **Décision 2026-11-17 : on ne touche à rien** tant que le projet reste en .NET 8. À reconsidérer lors d'une migration .NET 9.

### Session 2026-11-15 — Corrections massives Service + UI + Tray + Web

**Session marathon : ~50 corrections, 2 refontes UX, 1 feature (Org + Reverse DNS).**

#### Service — 14 bugs critiques corrigés

- [x] **`NetMonitorEngine.Start()`** : double `EmailDigestScheduler` (fuite Timer + double email) → un seul scheduler
- [x] **`NetMonitorEngine.Stop()`** : double `Dispose` sur `_evictTimer` → nettoyé
- [x] **`NetMonitorEngine.LoadBlockedIps()`** : enrichissement `IsKnownScanner` sur liste vide → corrigé (utilise `list` au lieu de `_blockedIps`)
- [x] **`NetMonitorEngine.GetStatsAsync()`** : lazy init `_geoIp` en doublon → supprimé (le constructeur garantit non-null)
- [x] **`NetMonitorSettings.Load()` + `Reload()`** : `TrustedScannerPatterns` mal mappé (sur `IgnoredProcesses` et `CriticalPatterns`) → mappé sur `ScannerPatterns`
- [x] **`IpcCommandHandler.HandleAddPattern()`** : double `AddPattern` + double `ReloadConfig` → appel unique
- [x] **`NetMonitorEngine.ReloadConfig()`** : ne propageait pas les changements à `_trustedScanners`, `_msRanges`, `_googleRanges` → hot-swap ajouté
- [x] **`TrustedScannerService`** : capture le tableau `ScannerPatterns` au constructeur → `UpdatePatterns()` ajoutée
- [x] **`ProcessTrustService.IsSignedBy()`** : ne valide pas la chaîne de certification (faille sécurité) → validation `WinVerifyTrust` via `TryGetAuthenticodePublisher`
- [x] **`WebHandler.BuildNetPage()`** : colonnes désalignées dans tableau 1 (alertes sans RemoteIp) → corrigé
- [x] **`LoginService.ValidateOtp()`** : `Attempts++` non atomique (race brute-force) → `lock` global
- [x] **`LoginService.PurgeExpired()`** : jamais appelé → timer 5 min dans `Program.cs`
- [x] **`EmailDigestScheduler.Enqueue()`** : déduplication sans fenêtre temporelle + O(n²) → `ConcurrentDictionary` avec fenêtre glissante 5 min
- [x] **`FirewallHelper.RemoveRule()`** : jamais appelé quand `WebEnabled=false` → `else` ajouté dans `RestartWebServer`

#### Service — 2 améliorations

- [x] **`GeoIpService : IDisposable`** : libère `HttpClient` + `SemaphoreSlim` (fuite sockets fermée)
- [x] **Arrêt propre du service** : `AppDomain.ProcessExit` + timeouts réduits `EtwConnectionWatcher` (7s → 2s)

#### Service — Feature Org + Reverse DNS

- [x] **`IntrusionEvent`** : + `Org` + `ReverseDns`
- [x] **`AuditGroupedEntry`** : + `Org` + `ReverseDns`
- [x] **`NetMonitorEngine`** : `GetAlerts`, `GetActiveIntrusions`, `GetAuditHistoryGrouped` enrichissent `Org` et `ReverseDns`
- [x] **`IpcCommandHandler`** : 5 handlers projettent `Org` + `ReverseDns`
- [x] **`ApiDetail`** : 3 DTOs avec `Org` + `ReverseDns`
- [x] **`MiniHttpServer /api/detail`** : 3 blocs enrichis (jointure `BlockedIpInfo` pour les retries)
- [x] **`NetMonitorEngine.FinalizeBlockedIpGeoAsync`** : `includeReverseDns: true` → les PTR sont maintenant résolus

#### Service — Sécurité IPC base64

- [x] **IPC `*-b64`** : 5 nouvelles commandes avec payload JSON base64
  - `block-ip-b64`, `set-web-config-b64`, `add-pattern-b64`, `set-manual-severity-b64`, `toggle-whitelist-entry-b64`
  - Résout l'injection via `|` et `&` dans les valeurs libres (messages, mots de passe)
  - Commandes legacy conservées pour rétrocompatibilité

#### UI WPF — 9 bugs corrigés

- [x] **`HandleGetConfig`** (Service) : 3 tableaux manquants (`safePatterns`, `criticalPatterns`, `whitelistPatterns`) → patterns effacés au Save
- [x] **`MergeConfigFile()`** (nouvelle méthode) : préserve les settings non modifiés par l'UI (GeoIp*, IgnoredProcesses, EnableProcessTrust, SuspiciousRemotePorts…)
- [x] **`BlacklistLastUpdate`** : parsing robuste (plus de réinitialisation à UtcNow)
- [x] **`StatsChartsPanel.Update()`** : granularité réinitialisée à chaque refresh → fallback supprimé
- [x] **`_refreshTimer.Tick`** : refresh bloqué si sélection active → période de grâce 2 min
- [x] **Web settings** dans `NetMonitor.config` au lieu de `web.config` → retirées
- [x] **`SeverityPickerWindow`** : + Bot/Crawler/ToCheck (cohérence enum)
- [x] **`_notifiedProblems`** : TTL 24h + borne 200 entrées
- [x] **`UiModels.cs` + `SeverityToBrushConverter.cs`** : dead code → renommés `.old`

#### UI WPF — Vague B (Org + Reverse DNS)

- [x] **`NetMonitorIpcClient`** : `NetAlert`, `BlockedIpRetryDto`, `AuditGroupedDto` exposent `org` et `reverseDns`
- [x] **`MainWindow.xaml.cs`** : 5 classes Row enrichies (`AlertRow`, `BlockedIpRow`, `GroupedAlertRow`, `AuditGroupedRow`, `BlockedIpRetryRow`) avec `Org` + `ReverseDns` + propriétés calculées
- [x] **`MainWindow.xaml`** : 5 grilles mises à jour :
  - `ActiveIntrusionsGrid` : + Pays + FAI (ASN) + Organisation + ToolTip PTR
  - `BlockedIpsGrid` : FAI → FAI (ASN), + Organisation + colonne Reverse DNS
  - `AlertsHistoryGrid` : FAI → FAI (ASN), + Organisation + ToolTip PTR
  - `AuditGrid` : FAI → FAI (ASN), + Organisation + ToolTip PTR
  - `BlockedRetriesGrid` : FAI → FAI (ASN), + Organisation + colonne Reverse DNS
- [x] **`MainWindow.xaml.cs`** : désélection par clic sur zone vide + touche Échap (toutes les grilles)
- [x] **`MainWindow.xaml.cs`** : alerte manquante sur `AddPatternFromBlockedIp_Click` sans sélection

#### UI WPF — Refonte boutons (aligné sur WPF)

- [x] **Retiré les boutons inline** ⚙ et 🏷️ des DataGrids
- [x] **Ajouté les boutons globaux** dans les barres d'action :
  - `BlockedIpsGrid` : ⚙ Forcer la sévérité / 🏷️ Créer une règle (futur)
  - `BlockedRetriesGrid` : idem + suppression des colonnes inline
- [x] **`PatternPickerWindow`** : titre "Créer une règle de classification (futur)" + bandeau d'avertissement + bouton rouge "Créer la règle" + "✖ Annuler"
- [x] **`SeverityPickerWindow`** : titre "Forcer la sévérité (cette IP uniquement)" + texte explicatif + correction du chevauchement Grid
- [x] **Nouveau bouton "↺ Restaurer les règles à l'origine"** dans la Zone de danger
- [x] **Route `restore-default-patterns`** (IPC) + `RestoreDefaultPatterns()` dans `NetMonitorSettings` + `ReevaluateAllBlockedIps()` appelé après

#### Tray — 10 bugs corrigés

- [x] **`countPrefix`** calculé mais jamais affiché → `[xN]` visible dans le popup
- [x] **Ranking severities** : Bot/Crawler/Trusted/Safe ne sont plus des menaces (ni côté Tray ni côté Service)
- [x] **Icon handle leak** : `DestroyIcon` ajouté après `Bitmap.GetHicon`
- [x] **Timers non disposés** à l'arrêt → `Stop + Dispose` pour les 3 timers
- [x] **`Exit()`** tuait toutes les UI (même celles lancées manuellement) → `_spawnedUiPids`
- [x] **`Exit()`** tuait le Service après 2.8s (cleanup prend ~4.5s) → attente portée à 5s + logs
- [x] **Commentaire watchdog** trompeur (60s affiché, 20s réel)
- [x] **`Models/Alert.cs`** : dead code → renommé `.old`
- [x] **`LoadSound`** : fuite `MemoryStream` documentée (volontaire)
- [x] **`GetProblems`/`GetWorstSeverity`** : TODO pour timeout IPC

#### Web — Refonte UX modales

- [x] **`WebHandler.cs`** : 5 tableaux enrichis (Org, FAI (ASN), Reverse DNS) + correction colspan
- [x] **`WebHandler.cs`** : retiré les boutons inline ⚙ et 🏷️ des lignes
- [x] **`WebHandler.cs`** : ajouté le radio de sélection au tableau 5 (Interceptions)
- [x] **`WebHandler.cs`** : data-attributes `data-isp/org/rdns` sur les `<tr>` (pour alimenter les modales)
- [x] **`NetPage.html`** : boutons globaux dans les barres d'action
- [x] **`NetPage.html`** : modale "Forcer la sévérité" (grille de 8 cartes colorées + Auto)
- [x] **`NetPage.html`** : modale "Créer une règle" (formulaire complet + aperçu + bandeau)
- [x] **`NetPage.html`** : CSS dédié (backdrop-filter, animation)
- [x] **`NetPage.html`** : fermeture ESC + clic sur fond assombri

#### Langues — 3 nouvelles clés × 4 fichiers

- [x] **`fr-FR.json`** : FAI (ASN), Organisation, Reverse DNS
- [x] **`en-GB.json`** : ISP (ASN), Organization, Reverse DNS
- [x] **`de-DE.json`** : ISP (ASN), Organisation, Reverse DNS
- [x] **`es-ES.json`** : ISP (ASN), Organización, Reverse DNS

#### Bugs de sévérité (Session 2026-11-15)

- [x] **`SetManualSeverity`** : retour `auto` utilise `GetBaseSeverityForDetector()` au lieu de `Severity.Warning` hardcodé → Blacklist revient en Critical
- [x] **`WorstSeverity`** : ignore Bot/Crawler/Trusted/Safe/Whitelisted → un scan Shodan ne fait plus passer le tray en orange
- [x] **SafePatterns** : retiré `amazonaws.com`, `akamai.net`, `apple.com` (faux "Safe" sur IPs blacklistées hébergées chez AWS/Akamai/Apple)
- [x] **CrawlerPatterns** : ajouté `infrawat.ch` + `hydra` (scanners agressifs, pas du malware avéré)
- [x] **CriticalPatterns** : retiré `infrawat.ch` (déplacé vers Crawler)
- [x] **`RestoreDefaultPatterns()`** : aligné sur le constructeur
- [x] **`HandleRestoreDefaultPatterns()`** : appelle `ReevaluateAllBlockedIps()` après restauration

#### Code mort supprimé

- [x] **Service** : `Alert.cs`, `AlertHistory.cs`, `AlertManager.cs` renommés `.old`
- [x] **Service** : 6 méthodes publiques mortes supprimées (`FirewallHelper.IsAlreadyBlocked`, `ServiceIpcServer.Stop`, `TrustedScannerService.Clear`, `GeoIpService.Clear`, `ProcessResolver.ClearCache`, `SeverityScorer.ExtractRootDomain`, `GoogleIpRangeService.IsCommonCrawlerIp`, `ViewRenderer.ClearCache`)
- [x] **UI** : `Models/UiModels.cs` + `Converters/SeverityToBrushConverter.cs` renommés `.old`
- [x] **Tray** : `Models/Alert.cs` renommé `.old`
- [x] **4 méthodes `Inspect()`** mortes supprimées dans `PortScanDetector`, `SuspiciousOutboundDetector`, `BeaconingDetector`, `UntrustedProcessDetector`

#### Résultats mesurés en production

- ✅ Les 3 IPs AWS blacklistées passent de "Safe" à "Critical"
- ✅ Les 11 IPs Hydra/Infrawat passent de "Critical" à "Crawler"
- ✅ 14 IPs réévaluées correctement à la restauration
- ✅ Le tray reste vert sur un scan Shodan (vague 4 corrigée)
- ✅ Les badges "Scanner" remplacent "Subnet"
- ✅ Les tooltips des badges ne sont plus vides

### Session 2026-11-11 — Login custom sur les 4 modules

**Remplacement du popup Basic Auth du navigateur par une page de login custom sur les 4 modules. NetMonitor a en plus l'OTP par email.**

#### Système d'authentification

- [x] **`SessionStore.cs`** dans les 4 modules : sessions 15 min en mémoire (`ConcurrentDictionary`), cookie `netmon_session` / `sysmon_session` / `rommon_session` / `mm_session` (HttpOnly, SameSite=Strict).
- [x] **`LoginPages.cs`** dans les 4 modules : page `/login` custom (style dark cohérent).
- [x] **`LoginService.cs`** dans les 4 modules : `CheckCredentials` (comparaison à temps constant via `CryptographicOperations.FixedTimeEquals`).

#### NetMonitor — login unifié + OTP

- [x] **Formulaire adaptatif** : `step=1` (credentials) → vérification → `step=2` (credentials + OTP) si IP distante.
- [x] **Fallback localhost / IP LAN** : bypass OTP, session directe.
- [x] **`LoginService.SendOtpIfNeededAsync`** : génère code 6 chiffres (`RandomNumberGenerator`), envoie SMTP via `EmailSender.SendAsync`.
- [x] **`LoginService.ValidateOtp`** : `FixedTimeEquals`, 3 tentatives max, expiration 5 min, single-use.
- [x] **`NetMonitorSettings.cs`** : +3 propriétés `OtpEnabled` / `OtpSessionMinutes` / `OtpCodeLength`.
- [x] **`NetMonitor.web.config`** : +3 lignes (défaut `OtpEnabled=false`).
- [x] **`MainWindow.xaml`** : `ToggleOtp` dans la section Serveur Web.
- [x] **`MainWindow.xaml.cs`** : handlers `ToggleOtp_Checked` / `ToggleOtp_Unchecked` + `ApplyOtpConfig()`.

#### SystemMonitor, RomMonitor, MediaMonitor — login simple (sans OTP)

- [x] **Patch `MiniHttpServer.cs`** (SystemMonitor, RomMonitor) et **`WebServer.cs`** (MediaMonitor) :
  - Routes publiques : `/login` (GET + POST), `/logout`.
  - Garde session sur les pages HTML.
  - Basic Auth conservé sur les routes API (`/api/*`, `/peers`, `/ping`, et pour MediaMonitor : `/history`, `/live`, `/status`, `/lastimage`).
  - Ressources statiques (`/resources/*`, `/favicon.ico`) sans auth.
- [x] **Pas d'OTP** sur ces 3 modules (lecture seule, pas d'action mutative critique).

#### Bouton Déconnexion

- [x] **`PeerStatusService.cs`** dans les 4 modules : bouton « 🚪 Déconnexion » dans la peerbar (toutes les pages HTML).

#### Fichiers supprimés (remplacés par la refonte)

- [x] `OtpService.cs`, `OtpPages.cs`, `OtpSessionStore.cs` (NetMonitor) → remplacés par `LoginService.cs`, `LoginPages.cs`, `SessionStore.cs`.

#### Comportement final

- **NetMonitor** : `OtpEnabled=false` → login simple (2 champs). `OtpEnabled=true` → login 3 champs (credentials puis OTP) sauf localhost/IP LAN.
- **SystemMonitor, RomMonitor, MediaMonitor** : login simple (2 champs) partout, pas d'OTP.
- **Clients API** (PollingEngine, Android, PeerStatusService) : Basic Auth seul sur les routes API, pas de session.
- **UI locale** (NetMonitor.UI, SystemMonitor.UI, etc.) : passent par IPC, pas par HTTP → pas impactées.

#### Tests validés

- [x] Login / logout sur les 4 modules depuis une autre machine du LAN (navigation privée).
- [x] `curl -u user:pass /api/summary` → 200 OK.
- [x] `curl /api/summary` (sans auth) → 401.
- [x] `curl -u user:pass /peers` → JSON.
- [x] Bouton Déconnexion → redirection `/login`, session supprimée.
- [x] Toggle OTP NetMonitor : ON/OFF → `NetMonitor.web.config` mis à jour → service rechargé à chaud.
- [x] Fallback localhost / IP LAN : bypass OTP.

#### Décision actée — HTTPS abandonné

- [x] **HTTPS — ABANDONNÉ** (décision 2026-11-11)
  - **Contexte** : LAN privé. Le certificat auto-signé impose une installation manuelle sur chaque navigateur (Chrome + Firefox séparément) pour un gain marginal en LAN.
  - **Alternatives retenues** : Basic Auth + OTP email + contrôle d'accès réseau (pare-feu, pas d'exposition Internet).
  - **Code reverté** : `HttpsSetupForm`, `CertificateHelper`, `WebUseHttps`/`WebCertThumbprint` supprimés. Les `MiniHttpServer` / `WebServer` sont revenus à `http://` en dur.
  - **Si besoin futur** : certificat Let's Encrypt (nécessite un domaine public) ou AC interne (AD CS) — hors périmètre.

### Session 2026-11-10 — Vérifications, correctifs Android, nettoyages

*(contenu inchangé — voir sections Correctifs Android, Tests réactifs, Planifiés validés, Nettoyages opportunistes)*

### Session 2026-11-09 — Optimisations NetMonitor + validation ToCheck

*(contenu inchangé)*

### Session 2026-11-08 — Client Android : 4 services en consultation

*(contenu inchangé)*

### Session 2026-11-08 — GeoIP : cache, quota, refresh + fix ScannerPatterns

*(contenu inchangé)*

### Vérifications one-shot

- [x] **`mcemonitor.keystore` n'est pas versionné** (vérifié 2026-11-09)

---

## ✅ Terminé antérieur (résumé)

- **2026-11-06** : nettoyage `MediaMonitor.Core` (4 packages → 2, ~50 Mo économisés), fix vignettes MP3, fix WinDivert 1058, protection `*.web.config` en lecture seule