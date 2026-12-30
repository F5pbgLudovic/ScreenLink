# ScreenLink — notes de projet (F5PBG)

Demande du 2026-11-08 : application smartphone pour voir l'écran + le son du téléphone sur le PC (Wi-Fi ou USB) et le commander à la souris, pour filmer des présentations avec OBS.

Demande du 2026-12-30 (V2.0) : rendre les deux applications bidirectionnelles : gérer aussi l'ordinateur depuis le smartphone, avec navigation sur l'écran et zoom à deux doigts ; version finie de qualité.

## V2.2 (2026-12-30, publiée) : bouton « Mise à jour »
Demande de F5PBG : un bouton de mise à jour automatique sur les deux applications.
- **PC** (`pc/src/Update.cs`, même principe que MeshLink) : `releases/latest` de GitHub, version = tag sans « v », fichier `ScreenLinkPC.exe` dont l'empreinte `digest` est obligatoire ; téléchargé à côté (`.nouveau`), vérifié, l'ancien renommé `.ancien` (effacé au démarrage suivant), relance avec `/restart` (attend la fermeture) et `/connect` si on était connecté. Recherche à l'ouverture puis toutes les 24 h : le bouton devient orange, rien n'est installé sans un clic.
- **Téléphone** (`Update.java`) : **aucun droit d'installer** (`REQUEST_INSTALL_PACKAGES` ferait classer l'application « dangereuse » par Play Protect, prouvé sur MeshLink) : le navigateur télécharge l'APK, l'utilisateur l'ouvre. Recherche à l'ouverture (au plus toutes les 6 h), version trouvée retenue (préférences `maj`).
- **Pour qu'une publication soit vue** : tag `vX.Y`, fichiers joints nommés `ScreenLink-X.Y.apk` et `ScreenLinkPC.exe` (GitHub calcule l'empreinte). Une installation par adb ne déclenche pas l'analyse de Google Play Protect (pas encore faite sur la 2.2). Les versions 1.x n'ont pas ce bouton : leur passage à la 2.2 se fait à la main.
- Essais : `maj.ps1` (17 contrôles, faux dépôt local par `/depot http://127.0.0.1:…`), `UpdateTest` dans `telephone.ps1` (122 contrôles en tout) ; recherche, téléchargement et vérification du PC essayés sur la vraie version 1.3 publiée. Sur le vrai téléphone (2.2 installée par adb le 2026-12-30) : l'application s'ouvre et le bouton répond « à jour (version 2.2) » ; restent le navigateur, l'installation d'une mise à jour et Play Protect.

## V2.1 (2026-12-30, publiée avec la 2.2)
Cinq demandes de F5PBG, à conserver :
1. **Image agrandie sur le téléphone** : un doigt qui glisse déplace l'image (état `PAN` de `GestureEngine`, `Out.zoomed()`) ; deux doigts qui glissent font alors la molette (décision pincement / glissement : un pincement à un doigt immobile n'est plus pris pour un glissement, pavé compris).
2. **Appui long = clic droit** : après l'appui long il faut s'écarter de 22 dp (au lieu de 10) pour passer au glisser, sinon un doigt qui roule en se levant perdait le clic droit.
3. **Sans liaison, jamais la dernière image** : `PcOverlayView.setCover` (écran neutre « Absence de liaison » / « Liaison interrompue »), retiré à la première image affichée (`onSurfaceTextureUpdated`). PC muet depuis 4,5 s : « Liaison interrompue » sans attendre la coupure à 8 s, gestes ignorés. Même règle dans la fenêtre du PC (`VideoView.SetCover`, `Clear`).
4. **Clic droit sur le téléphone affiché par le PC** = menu (`MainForm.ShowViewMenu`) : masquer / afficher les commandes (retenu : `BarsHidden`), connecter, Retour (qui était le clic droit), Accueil, Récents, Réveiller.
5. **Veille du téléphone** : il répond à chaque ping par `awake=0|1` (et prévient aussitôt via SCREEN_ON/OFF) ; le PC affiche « Téléphone en veille », un clic envoie la touche Réveil (traitée par `CaptureService.wake`, sans le service d'accessibilité). Case **Pas de veille** (`NoSleep`, octet facultatif 11 des réglages) : verrou d'écran atténué tant que le PC est connecté. Verrou Wi-Fi pendant tout le partage (sinon le PC ne pourrait plus réveiller). Permission `TURN_SCREEN_ON` pour Android 13 et plus.

La réponse aux pings corrige aussi un défaut ancien : son décoché et image fixe, rien n'arrivait au PC et il coupait au bout de 8 s.

Essais (sur le PC seul) : `run.ps1` (44 essais de gestes), `telephone.ps1` (111 contrôles, dont `PhoneShareTest` pour la veille côté téléphone), `fenetre.ps1` (17 contrôles de la fenêtre PC face à `FauxTelephone.cs`, menu actionné par l'accessibilité Windows, captures).
**Pas essayé sur le vrai téléphone** (ces fonctions, même après l'installation de la 2.2) : réveil réel par le PC, « Pas de veille », appui long au doigt, déplacement au doigt dans l'image agrandie, écran neutre sur une vraie coupure Wi-Fi. Android 15 (QPR1 et plus) arrête la capture au verrouillage : sans objet sur son Android 12.
Ne pas lancer deux essais `telephone.ps1` à la fois (un script arrêté par une erreur peut laisser Gradle tourner) : images retardées et faux échecs. Le lancer avec `pwsh`, pas `powershell.exe`.

## V2.0 : commander le PC depuis le téléphone

### PC (serveur, port **27184** TCP + découverte UDP)
- `PcServer.cs` : `PcServer` (accepte les seules adresses du réseau local, un téléphone à la fois, 5 codes faux → 1 min ; découverte ; `adb reverse` pour l'USB ; `Disconnect` envoie `bye=1`, `Renew` coupe pour que le téléphone se reconnecte) et `PcSession` (lecture, écriture avec priorités infos > son > image, boucle image : capture → NV12 → H.264, images sautées s'il en reste 3 en file, image fixe réencodée pour l'affiner ; ligne « diag : » toutes les 10 s).
- `ScreenCapture.cs` : duplication du bureau **DXGI** (appels COM par table de méthodes), repli **GDI** ; BGRA → NV12 BT.709 avec réduction et rotation. **Écran pivoté** : la taille et le sens viennent du rectangle du bureau et de la taille réelle de la texture (DXGI donne ici ModeDesc déjà tourné mais la texture non). **Traces de la souris** activées : Windows dessine le curseur dans l'image DXGI (le téléphone n'en ajoute alors pas).
- `H264Encoder.cs` : encodeur MFT matériel (NVIDIA ici, asynchrone), repli logiciel Microsoft ; faible latence, débit constant, pas d'images B, image clé toutes les 10 s et à la demande.
- `LoopbackAudio.cs` (WASAPI, son de la sortie par défaut, PCM 16 bits stéréo), `Injector.cs` (SendInput : souris absolue sur le bureau virtuel, texte Unicode, raccourcis ; presse-papiers ; curseur), `Firewall.cs`, `ServerForm.cs` (fenêtre « Commander ce PC »).
- Réglages : `%APPDATA%\ScreenLinkPC\settings.ini` (`ServerOn`, `ServerPin`, `ServerPort`, `ServerAudio`, `ServerUsb`, `Tray`) ; journal `log.txt` à côté. La variable `SCREENLINK_DATA` change ce dossier (essais). Arguments : `/tray` (démarrage caché), essais `/srv-loopback /srv-dryinput /srv-gdi /srv-soft /srv-form`.

### Android (client)
- `pc/` (Java pur, essayé sur PC) : `PcClient` (protocole), `Discovery`, `ViewTransform` (zoom et déplacement), `GestureEngine` (gestes des deux modes).
- `PcConnectActivity` (recherche, adresse, code, USB ; raccourci d'application `res/xml/shortcuts.xml`), `PcControlActivity` (plein écran, barre ☰, bouton 🖥 des écrans sous ☰, touches, reconnexion toutes les 3 s), `PcVideoDecoder` (MediaCodec vers TextureView, faible retard, repart d'une image clé en cas de retard), `PcAudioPlayer` (AudioTrack, rattrapage, non recapturable), `PcKeyboardView` (clavier virtuel, corrections rejouées en retours arrière), `PcOverlayView` (curseur, messages, chiffres), `KeyMap`.
- Diagnostic : `adb shell cat /sdcard/Android/data/fr.f5pbg.screenlink/files/diag.log` (images/s, débit, latence, pertes, coupures du son toutes les 10 s), étiquette logcat `ScreenLinkPC`.

### Protocole PC ↔ téléphone (mêmes trames)
Serveur PC : `"SLPC"`+version(1)+nonce(16) ; téléphone : SHA-256(nonce+code) ; PC : 0 OK, 1 code faux, 2 occupé, 3 bloqué.
PC → téléphone : 1 config vidéo (L,H 2 o + SPS/PPS), 2 image (pts 8 + clé 1 + Annex B), 3 config son (fréquence 4 + voies 1), 4 son PCM (20 ms), 5 infos `clé=valeur` (name, screens=`1920x1080*,…`, screen, size, capture, encoder, audio, locked, blocked, error, bye), 6 forme du curseur (L,H,xChaud,yChaud 2 o + ARGB), 7 position du curseur (x,y flottants 0-1 + état : 0 pas sur cet écran, 1 à dessiner, 2 déjà dans l'image), 8 presse-papiers (UTF-8), 9 pong.
Téléphone → PC : 20 réglages (taille 2, images/s 1, débit kbit 4, son 1, écran 1 [255 = principal], 0), 21 souris (action 0 déplacer 1 appuyer 2 relâcher 3 clic, bouton 1 G 2 D 3 M, x, y), 22 molette (x, y [x<0 : à la position du curseur], dx, dy : 120 = un cran), 23 touche (code Windows 2, action 0 frappe 1 appui 2 relâchement, modificateurs 1 Ctrl 2 Alt 4 Maj 8 Win), 24 texte (modificateurs + UTF-8), 25 image clé, 26 ping (horloge 8 + dernier aller-retour 2), 27 presse-papiers (coller 1 + UTF-8), 28 demander le presse-papiers, 29 commande (1 = verrouiller), 30 nom de l'appareil.
Découverte : UDP `SLDISC1?` → `SLDISC1!\nname=…\nport=…\n`.

### Essais de la V2.0 (2026-12-30, sur le PC seul)
`tests\run.ps1` : gestes et zoom (37 essais), liaison complète avec le code Java de l'application (découverte, image, son 44,1 kHz, commandes notées), image décodée. Vérifié en plus : écran vertical (DXGI identique au repli GDI), encodeur logiciel, **vraie souris et vrai clavier** (`-Saisie` : accents, raccourcis, clics, double-clic, molette, glisser, les trois écrans), charge du PC (environ 8 % d'un cœur, 0,4 ms de conversion + 16 ms d'encodage par image).
`tests\telephone.ps1` : **les vrais écrans de l'application** sous Android simulé (Robolectric 4.13, API 34), face au serveur PC en `/srv-dryinput` — 91 vérifications (gestes, zoom, barres, clavier virtuel et branché, écrans du PC et bouton 🖥, réglages, reconnexion, code faux, portrait). La sortie de Gradle reste dans `tests\telephone\` (ignorée par git) : AGP refuse un dossier de compilation sur un autre disque que les sources.
**Sur le vrai téléphone** (OnePlus Nord AC2003, Android 12, débogage sans fil ; serveur d'essai en `/srv-dryinput`, liaison par le chemin USB `adb reverse`) : APK 2.0 installé par-dessus la 1.3 (service d'accessibilité resté actif), image décodée (couleurs et sens justes, ~27 images/s quand l'écran bouge, latence 3 à 40 ms), son reçu sans coupure, toucher / appui long / glisser / double toucher aux bonnes coordonnées, bandes noires inertes, changement d'écran (dont l'écran vertical), barre ☰, clavier Gboard (majuscule, é, apostrophe, Effacer, Entrée), barre de touches, rotation par le bouton, reconnexion automatique après l'arrêt du serveur (3 s).
**Pas encore essayé** : le pilotage réel de la souris et du clavier depuis le téléphone (fait sur PC avec `run.ps1 -Saisie` seulement), le Wi-Fi avec le pare-feu, le câble USB, le zoom à deux doigts sur le vrai téléphone (adb ne sait pas faire deux doigts), le presse-papiers, un écran verrouillé ou une demande UAC.

### Pièges relevés (à ne pas réintroduire)
- Le serveur ne filme qu'à partir de `version > 0` : les **premiers** réglages doivent toujours l'incrémenter, même identiques aux valeurs de départ (1920, 30, 8000, écran principal = les réglages par défaut du téléphone). Sinon : aucune image au premier usage. `run.ps1` envoie donc l'écran 255.
- « Relancer en administrateur » : objets d'instance unique créés avec des droits complets pour l'utilisateur (sinon la copie lancée normalement plante), et `Server.Renew()` avant de quitter (sans « bye », le téléphone se reconnecte).
- Gboard en clavier flottant (paysage) se rouvre tout seul à chaque rotation tant que la vue reste un champ de saisie : `PcKeyboardView.setEditing` ne l'ouvre que le temps où le clavier est demandé. Le clavier flottant a une hauteur nulle : la fermeture se détecte par sa visibilité, pas par sa hauteur.
- Android montre la barre de navigation tant que le clavier est ouvert (à droite en paysage) : la compter dans les marges, sinon ☰ passe dessous.
- Essais par adb : un `am start` juste après `adb install -r` peut être aussitôt retiré par la mise à jour du paquet, et les touchers suivants partent dans l'application d'en dessous. Attendre quelques secondes, `am start -W`, et vérifier `mCurrentFocus` avant chaque toucher.

## Architecture
- **Android** (`android\`, Java pur, package `fr.f5pbg.screenlink`, minSdk 26, targetSdk 34) :
  - `CaptureService` : service au premier plan (type mediaProjection), serveur TCP port **27183**, un seul client, gère le VirtualDisplay (créé une fois, redimensionné ensuite : Android 14 interdit d'en recréer un), rotation via DisplayListener.
  - `Session` : défi SHA-256(nonce + code), encodeur MediaCodec H.264 sur surface (1 image clé/s, répétition d'image 100 ms), capture audio AudioPlaybackCapture (PCM 48 kHz stéréo 16 bits, 20 ms), file d'envoi avec abandon des images en retard puis attente d'une image clé.
  - `InputService` : service d'accessibilité : doigt virtuel par traits continus `continueStroke`, molette = balayage/pincement, touches globales, saisie par ACTION_SET_TEXT.
  - `MainActivity` : IP, code, démarrage/arrêt ; extra `--ez start true` pour démarrer par adb.
- **PC** (`pc\src`, C# .NET Framework 4, csc, x64) : `Link` (protocole), `MfDecoder` (décodeur H.264 Media Foundation via COM, sortie NV12, faible latence), `VideoView` (NV12 vers BGRA BT.709 parallèle, souris vers touchers), `AudioOut` (waveOut, 60 ms de préremplissage, rattrapage au-delà de 300 ms), `Adb`, `MainForm`.

## Protocole (TCP, trames `[type:1][longueur:4 grand-boutiste][données]`)
Serveur : `"SLNK"`+version(1)+nonce(16) ; client : SHA-256(nonce+code) ; serveur : 0 OK, 1 code faux, 2 occupé, 3 bloqué.
Serveur vers PC : 1 config vidéo (L,H sur 2 octets + SPS/PPS), 2 image (pts 8 + clé 1 + Annex B), 3 config audio, 4 audio PCM, 5 infos texte `clé=valeur` (name, input, audio ; awake=0|1 à la connexion, en réponse à chaque ping et à chaque allumage / extinction de l'écran ; dnd=0|1 renvoyé après les réglages : « Ne pas déranger » autorisé ou non).
PC vers serveur : 10 toucher (action, x, y flottants 0-1), 11 molette, 12 touche, 13 texte UTF-8, 14 réglages (taille 2 o, fps, débit 4 o, son, Mute tel, Pas de notif, Pas de veille : les trois derniers octets sont facultatifs), 15 image clé, 16 ping (2 s ; coupure après 8 s de silence).
Dimensions encodées multiples de 16 (pas de bordure de décodage) ; les coordonnées sont normalisées.

## État V1.3 (2026-11-10, publiée ; l essentiel des essais date de la V1.1)
V1.0 publiée sans essai de bout en bout. **Essais du 2026-11-08 sur le OnePlus (Android 12) avec un banc de test PC (mêmes Link/MfDecoder/VideoView) : connexion, image H.264 décodée (864x1920, couleurs BT.709 correctes), son capté (YouTube), touche Accueil et glissement exécutés par le service d accessibilité : OK.** V1.1 : case « Mute tel » (volume média du téléphone à 0 pendant la prise, son toujours transmis au PC, volume rétabli à la déconnexion) ; il manquait la permission MODIFY_AUDIO_SETTINGS (sans elle setStreamVolume est ignoré en silence : les boutons Vol +/− de la 1.0 ne marchaient pas non plus) ; setStreamVolume(0) puis repli sur ADJUST_MUTE. Reste à essayer : fenêtre PC réelle avec souris, mode USB complet, rotation, clavier/texte, Android 14.

## Chaîne d'outils
`android\build.ps1` utilise la chaîne d'outils portable dont le chemin est en tête du script (JDK, Gradle, SDK) ; `android\local.properties` (non publié) donne `sdk.dir`. Clé `screenlink.jks` hors dépôt.

**V1.1 — corrections vérifiées par F5PBG (connexion stable)** : fil de décodage séparé et double tampon côté PC, son waveOut avec 16 tampons ; côté téléphone file son prioritaire, image envoyée d'une traite (l'envoi par morceaux laissait s'intercaler du son au milieu d'une image : « trame invalide », déconnexion immédiate), AudioTrack silencieux contre le gel HANS du OnePlus ; fenêtre PC qui garde le ratio du téléphone à l'agrandissement comme à la réduction.

**V1.2 (2026-11-09)** :
- **Case « Pas de notif »** (PC, 10e octet des réglages) : le téléphone passe en « Alarmes seulement » (`INTERRUPTION_FILTER_ALARMS`) pendant la prise, plus de bandeaux dans l'image ; le filtre d'avant est mémorisé (`dndPrev` dans les préférences `sl`) et rétabli à la déconnexion, à l'arrêt du service ou au prochain arrêt. Permission `ACCESS_NOTIFICATION_POLICY` + bouton « Autoriser Ne pas déranger » dans l'appli (accès à donner une fois). Sans cet accès, le téléphone répond `dnd=0` et le PC affiche un avertissement. **Essayée par F5PBG (2026-11-09) : le son média reste bien transmis en mode Alarmes.**
- **Rotation portrait/paysage** : le décodage était correct (essais avec un banc `rot.exe`), le défaut était la fenêtre PC. `FitWindow` calcule la hauteur des barres avec la largeur cible (itération), `FixRows()` fixe la hauteur des rangées de boutons à chaque `OnResize` (les `FlowLayoutPanel` AutoSize ancrés en haut ne recalculent pas leur hauteur), second ajustement 250 ms après un changement de configuration vidéo. Essayé dans les deux sens sur le OnePlus.
- **Bouton rouge d'arrêt** sur le téléphone (à droite de l'état « PC connecté ») : arrête le service (volume et « Ne pas déranger » rétablis), ferme l'appli, retire la tâche des récents et termine le processus.
- Version 1.2 (code 3) affichée dans l'appli, l'APK et le titre de la fenêtre PC.
- À savoir : les antivirus (AVG, Norton) signalent l'APK comme « suspect » à chaque installation (capture d'écran + accessibilité + hors Play Store) ; il faut le déclarer sûr. Après `adb install -r` ou une désinstallation, le service d'accessibilité est à réactiver et un nouveau code est généré après désinstallation.
- Reste à essayer : mode USB complet, saisie de texte, Android 14.

**V1.3 (2026-11-10)** :
- **Bouton Connecter coloré** (`UpdateConnectUi`) : rouge sans connexion, orange pendant l'essai (« Annuler »), vert une fois connecté (« Déconnecter »).
- **Case « Auto »** (réglage `Auto` dans `%APPDATA%\ScreenLinkPC\settings.ini`) : reconnexion automatique toutes les 15 s après une perte (`RetryTick`, minuterie de 1 s, `RETRY_S` = 15, compte à rebours dans la barre d'état). `wantLink` = l'utilisateur a demandé la connexion et ne l'a pas coupée lui-même ; pas de nouvel essai après un clic sur Déconnecter/Annuler, après « Code incorrect » (le téléphone bloque 1 min après 5 erreurs) ni si le code ou l'IP manque. Essayé en vrai : arrêt du partage par le bouton rouge du téléphone, relance, le PC se reconnecte seul au prochain essai. Non essayé en mode USB.
- **Fenêtre PC mémorisée** : taille et position sont enregistrées à chaque fin de redimensionnement et à la fermeture (pas quand les barres sont masquées par F10) et reprises à l'ouverture (`restoredGeom`). À l'arrivée de la première image, `FitFirst` ne touche la fenêtre que si ses proportions ne correspondent plus à celles du téléphone (écart > 3 %) ; sans réglage mémorisé, la fenêtre est dimensionnée sur le téléphone et centrée comme avant. Largeur minimale 430 px.
- Version 1.3 (code 4) dans l'appli, l'APK et le titre de la fenêtre PC.
- Pièges de test : `adb` sous Git Bash réécrit `/sdcard` (utiliser `MSYS_NO_PATHCONV=1`) ; pas de redirection binaire par PowerShell ; rotation forcée par `adb shell cmd window user-rotation lock 0|1` (`free` pour rendre la main) ; le téléphone se reverrouille tout seul, vérifier `mWakefulness` avant un essai ; les antivirus (AVG, Norton) réagissent à chaque installation de l'APK.
- Reste à essayer : mode USB complet (et reconnexion en USB), saisie de texte, Android 14.
