# ScreenLink V2.2 @F5PBG 2026

**Français** · [English below](#english)

**[Télécharger la dernière version](https://github.com/F5pbgLudovic/ScreenLink/releases/latest)** (application du smartphone et programme PC)

Relie un smartphone Android et un PC Windows **dans les deux sens**, image et son, par **Wi-Fi** (même réseau) ou par **câble USB** :

1. **Le téléphone sur le PC** : voir et commander le smartphone depuis le PC (idéal pour filmer une démonstration avec **OBS Studio**).
2. **Le PC sur le téléphone** *(nouveau en 2.0)* : voir, entendre et commander l'ordinateur depuis le smartphone, avec zoom à deux doigts.

| Programme | Rôle |
|---|---|
| `ScreenLink-2.2.apk` | à installer sur le smartphone (Android 8 minimum ; son du téléphone vers le PC : Android 10 minimum) |
| `ScreenLinkPC.exe` | à lancer sur le PC Windows 10/11 (un seul fichier, rien à installer) |

Prendre la même version (2.2) pour les deux programmes.

## Commander le PC depuis le téléphone

### Mise en route (une fois)
1. PC : lancer `ScreenLinkPC.exe`, toucher le bouton bleu **Commander ce PC depuis le téléphone**, cocher **Autoriser le téléphone à voir et commander ce PC**. Un **code à 6 chiffres** s'affiche.
2. En Wi-Fi : toucher **Autoriser dans le pare-feu Windows** (Windows demande une confirmation). En câble : cocher **Aussi par câble USB** (débogage USB activé sur le téléphone).
3. Téléphone : ScreenLink → **Commander le PC depuis ce téléphone** (ou appui long sur l'icône → *Commander le PC*). Le PC apparaît tout seul dans la liste ; sinon saisir son adresse. Saisir le code, **Connecter**.

### Gestes

| Sur le téléphone | Mode **Tactile** (par défaut) | Mode **Pavé tactile** |
|---|---|---|
| Toucher | clic à l'endroit touché | clic là où est le curseur |
| Deux touchers rapprochés | double-clic | double-clic |
| Appui long | clic droit | clic droit |
| Appui long puis glisser | glisser / sélectionner | glisser / sélectionner |
| Toucher puis glisser | — | glisser-déposer |
| Un doigt qui glisse, image entière | défilement | déplace le curseur |
| Un doigt qui glisse, image agrandie | **déplace l'image** sur le téléphone | déplace le curseur, l'image suit |
| Deux doigts qui s'écartent ou se rapprochent | **zoom** | **zoom** |
| Deux doigts qui glissent | image agrandie : défilement | défilement |
| Toucher à deux doigts | clic droit | clic droit |

En mode Tactile, les bandes noires autour de l'image ne cliquent pas ; le zoom à deux doigts marche partout. L'appui long vibre au bout d'une demi-seconde : relâcher fait le clic droit.

### La barre ☰
Le bouton rond **☰** (on peut le déplacer) ouvre : **Clavier** (accents et symboles compris), **Touches** (Échap, Tab, Ctrl, Alt, Maj, Win, flèches, F1 à F12, Copier, Coller, Alt+Tab, Alt+F4, Bureau, gestionnaire des tâches…), **Tactile / Pavé**, **Ajuster** (tout l'écran), **Écran** (PC à plusieurs écrans), **Son**, **Copier du PC** et **Coller au PC** (presse-papiers), **Image** (netteté jusqu'à la taille du PC, 15 à 60 images/s, 2 à 30 Mbit/s), **rotation** (auto, paysage, portrait), **Infos** (images/s, débit, latence), **Verrouiller** le PC, **Quitter**.

**Plusieurs écrans sur le PC** : un petit bouton **🖥** sous ☰ passe à l'écran suivant d'un toucher ; un appui long affiche la liste (taille et sens de chaque écran). L'écran choisi est retenu pour ce PC.

Un Ctrl, Alt, Maj ou Win touché une fois vaut pour la touche suivante ; un appui long le verrouille. Un clavier ou une souris branchés au téléphone fonctionnent aussi.

Sans liaison, le téléphone n'affiche jamais la dernière image reçue : un écran neutre indique **Absence de liaison** (pas encore connecté) ou **Liaison interrompue** (perdue en cours de route). Si la liaison est perdue, le téléphone réessaie tout seul. S'il est déconnecté depuis le PC, il ne réessaie pas. Fermer la fenêtre de ScreenLinkPC la garde près de l'horloge tant que l'accès est autorisé ; la case **Démarrer avec Windows** le rend toujours disponible.

## Voir le téléphone sur le PC
1. Smartphone : ScreenLink → **Démarrer le partage**, accepter la capture de l'**écran entier**.
2. Toucher **Activer la commande à la souris**, ouvrir *Applications installées* → **ScreenLink** → activer. Ce service d'accessibilité permet à la souris du PC de toucher l'écran ; sans lui, on voit sans commander.
3. PC : `ScreenLinkPC.exe`. **Wi-Fi** : saisir l'adresse IP et le code affichés sur le téléphone, *Connecter*. **USB** : débogage USB activé, choisir *USB*, saisir le code, *Connecter* (le PC cherche `adb.exe` à côté de l'exe, dans le PATH ou `C:\Android`).

Sur le téléphone, le **bouton rouge d'arrêt** arrête le partage et ferme l'application.

- Le bouton **Connecter** est rouge sans connexion (orange pendant l'essai, vert connecté). La case **Auto** relance la connexion toutes les 15 s après une perte (jamais après un code incorrect ni après Déconnecter).
- **Clic gauche** = doigt (toucher, glisser, appui long), **clic droit** = menu (masquer ou afficher les commandes, Retour, Accueil, Récents, Réveiller, Connecter), **clic milieu** = Accueil, boutons latéraux = Retour / Récents. **Molette** = défilement, **Maj + molette** = horizontal, **Ctrl + molette** = zoom. Le texte tapé, Ctrl+V, Entrée, Effacer et Échap (= Retour) vont dans le champ de texte du téléphone.
- Boutons : Retour, Accueil, Récents, Notifications, Réglages rapides, Vol +/−, Réveil, Verrou, **PNG**. Réglages à chaud : taille, images/s, débit, son, **Mute tel**, **Pas de notif** (mode « Alarmes seulement » pendant la prise, à autoriser une fois sur le téléphone), sortie audio, muet.
- La fenêtre se rouvre à la taille et à la position mémorisées. **OBS Studio** : *clic droit → Masquer les commandes* (ou **F10**) ne laisse que le téléphone → source « Capture de fenêtre » ; ce choix est retenu. *Montrer le doigt* dessine un cercle sous la souris.
- **Veille du téléphone** : la fenêtre du PC affiche « Téléphone en veille » ; un clic le réveille (ou le bouton *Réveil*). S'il a un code de verrouillage, il faut le saisir, à la souris ou sur le téléphone. La case **Pas de veille** garde l'écran allumé (atténué) tant que le PC est connecté.
- Sans liaison, la fenêtre affiche *Absence de liaison* ou *Liaison interrompue*, jamais la dernière image.

## Mise à jour
Les deux applications ont un bouton **Mise à jour**. Elles regardent à leur ouverture si une version plus récente est publiée sur GitHub : le bouton devient alors orange.
- **PC** : un clic puis *Oui* ; ScreenLink télécharge la nouvelle version, vérifie son empreinte, prend sa place et redémarre. Aussi proposé dans le menu près de l'horloge et dans celui du clic droit. Rien n'est installé sans votre accord.
- **Téléphone** : *Télécharger* ouvre le fichier dans le navigateur ; ouvrez-le ensuite pour l'installer (la première fois, Android demande d'autoriser le navigateur à installer des applications). L'application n'installe rien elle-même : Google Play Protect classe « dangereuses » celles qui le font. Si la commande à la souris n'est plus active après la mise à jour, réactivez ScreenLink dans Accessibilité.

## Sécurité
- Chaque sens a son **code à 6 chiffres** (échange défi/réponse SHA-256 : le code ne circule pas), une seule connexion à la fois, blocage d'une minute après 5 erreurs.
- **Commander le PC** est **désactivé par défaut**. Une fois autorisé, seules les adresses du réseau local sont acceptées. Qui connaît le code peut tout faire sur votre PC : ne le donnez pas, et désactivez la case quand vous ne vous en servez plus.
- Le trafic n'est **pas chiffré** : réseau de la maison uniquement, pas de Wi-Fi public, pas d'ouverture de port sur la box.
- Le service d'accessibilité du téléphone est puissant : désactivez-le quand vous ne vous en servez pas.

## Limites
**Commander le PC**
- Windows interdit à un programme ordinaire de voir ou commander l'**écran de verrouillage**, l'écran d'ouverture de session et les **demandes d'autorisation** (fenêtres « Voulez-vous autoriser… ») : il faut agir au PC. Un PC verrouillé depuis le téléphone se déverrouille au PC. Ctrl+Alt+Suppr n'est pas possible.
- Les fenêtres lancées **en administrateur** n'obéissent que si ScreenLinkPC est relancé en administrateur (bouton prévu).
- Le PC doit être allumé, avec une session ouverte, et ScreenLinkPC lancé.
- Le son du PC continue de sortir aussi sur le PC.

**Voir le téléphone**
- Contenu protégé (applications bancaires, certaines vidéos) : écran noir ; certaines applications interdisent la capture du son.
- Les touchers passent par un service d'accessibilité : glissements un peu moins fluides qu'avec scrcpy.
- Android redemande l'autorisation de capture à chaque démarrage du partage.

Les antivirus (AVG, Norton) peuvent signaler l'APK (capture d'écran + accessibilité, hors Play Store) : à déclarer sûr.

## Compiler
- Android : `android\build.ps1` (JDK, Gradle et SDK Android portables ; chemin de la chaîne d'outils en tête du script). Clé `screenlink.jks` non publiée (l'APK n'est signé que si elle existe).
- PC : `pc\build.ps1` (compilateur C# fourni avec Windows, aucune dépendance). Icônes : `tools\makeicon.ps1`.
- Essais sans téléphone : `tests\run.ps1` (ajouter `-Saisie` pour essayer la vraie souris et le vrai clavier dans une fenêtre d'essai).
- Essais de l'application du téléphone sans téléphone : `tests\telephone.ps1` (Android simulé, face au vrai serveur PC en mode « commandes notées »).
- Essais de la fenêtre PC qui affiche le téléphone : `tests\fenetre.ps1` (faux téléphone, captures, aucun clic réel).
- Essais du bouton « Mise à jour » du PC : `tests\maj.ps1` (faux dépôt sur le PC ; demande Python).

Protocoles et notes de projet : [LISEZMOI.md](LISEZMOI.md). Licence GPL v3.

---

## English

**[Download the latest version](https://github.com/F5pbgLudovic/ScreenLink/releases/latest)**

Links an Android phone and a Windows PC **both ways**, video and audio, over **Wi-Fi** (same network) or **USB**:

1. **Phone on the PC**: view and control the phone from the PC (great for app demo videos with **OBS Studio**).
2. **PC on the phone** *(new in 2.0)*: view, hear and control the computer from the phone, with two-finger zoom.

| File | Purpose |
|---|---|
| `ScreenLink-2.2.apk` | install on the phone (Android 8+; phone audio to PC needs Android 10+) |
| `ScreenLinkPC.exe` | run on Windows 10/11 (single file, nothing to install) |

Use the same version (2.2) for both.

### Control the PC from the phone

**Set-up (once)**
1. PC: run `ScreenLinkPC.exe`, press the blue button **Control this PC from the phone**, tick **Let the phone view and control this PC**. A **6-digit code** is shown.
2. Wi-Fi: press **Allow in Windows Firewall** (Windows asks for confirmation). Cable: tick **Also over USB cable** (USB debugging enabled on the phone).
3. Phone: ScreenLink → **Control the PC from this phone** (or long press the icon → *Control the PC*). The PC shows up in the list; otherwise type its address. Type the code, **Connect**.

**Gestures**

| On the phone | **Touch** mode (default) | **Trackpad** mode |
|---|---|---|
| Tap | click where you tap | click at the pointer |
| Double tap | double click | double click |
| Long press | right click | right click |
| Long press, then drag | drag / select | drag / select |
| Tap, then drag | — | drag and drop |
| One finger drag, full picture | scroll | moves the pointer |
| One finger drag, zoomed picture | **moves the picture** on the phone | moves the pointer, the picture follows |
| Pinch | **zoom** | **zoom** |
| Two fingers drag | zoomed picture: scroll | scroll |
| Two-finger tap | right click | right click |

In touch mode the black bars around the picture do not click; pinch zoom works everywhere. A long press vibrates after half a second: lift your finger for the right click.

**The ☰ bar**: the round **☰** button (you can move it) opens: **Keyboard**, **Keys** (Esc, Tab, Ctrl, Alt, Shift, Win, arrows, F1–F12, Copy, Paste, Alt+Tab, Alt+F4, Desktop, task manager…), **Touch / Trackpad**, **Fit**, **Screen** (PCs with several screens), **Sound**, **Copy from PC** and **Paste to PC** (clipboard), **Picture** (sharpness up to the PC size, 15–60 fps, 2–30 Mbit/s), **rotation**, **Info** (fps, bit rate, latency), **Lock PC**, **Quit**.

With several PC screens, a small **🖥** button under ☰ shows the next one (long press: the list); the chosen screen is remembered. Ctrl, Alt, Shift or Win tapped once apply to the next key; a long press locks them. A keyboard or mouse plugged into the phone works too.

Without a link the phone never keeps the last picture: a plain screen says **No connection** (not connected yet) or **Connection lost**, and the phone retries by itself unless it was disconnected from the PC. Closing the ScreenLinkPC window keeps it next to the clock while access is allowed; **Start with Windows** makes it always available.

### View the phone on the PC
1. Phone: ScreenLink → **Start sharing**, accept capturing the **entire screen**.
2. Press **Enable mouse control**, open *Installed apps* → **ScreenLink** → turn it on. This accessibility service lets the PC mouse touch the screen; without it you can only watch.
3. PC: run `ScreenLinkPC.exe`. **Wi-Fi**: enter the IP address and code shown on the phone, *Connect*. **USB**: USB debugging on, choose *USB*, enter the code, *Connect* (the PC looks for `adb.exe` next to the exe, in the PATH or in `C:\Android`).

The phone's **red stop button** stops sharing and closes the app.

- The **Connect** button is red without a link (orange while trying, green once connected). **Auto** retries every 15 s after a loss (never after a wrong code or after *Disconnect*).
- **Left click** = finger (tap, drag, long press), **right click** = menu (hide or show the controls, Back, Home, Recents, Wake, Connect), **middle click** = Home, side buttons = Back / Recents. **Wheel** = scroll, **Shift + wheel** = horizontal, **Ctrl + wheel** = zoom. Typed text, Ctrl+V, Enter, Backspace and Esc (= Back) go to the phone's text field.
- Buttons: Back, Home, Recents, Notifications, Quick settings, Volume +/−, Wake, Lock, **PNG**. Live settings: size, fps, bit rate, audio, **Mute tel** (phone media volume muted while the PC plays the sound), **No notif** (“alarms only” while connected, to be allowed once on the phone), audio output, mute.
- The window reopens at the same size and place. **OBS Studio**: *right click → Hide the controls* (or **F10**) shows only the phone → “Window Capture” source; this choice is remembered. *Show finger* draws a circle under the mouse.
- **Phone screen off**: the window says so; a click wakes it (or the *Wake* button). A lock code still has to be typed. **No sleep** keeps the screen on (dimmed) while the PC is connected.
- Without a link the window says *No connection* or *Connection lost*, never the last picture.

### Updates
Both apps have an **Update** button. They check at start whether a newer version is published on GitHub: the button then turns orange.
- **PC**: click, then *Yes*; it downloads the new version, checks its SHA-256, replaces itself and restarts. Also in the menu next to the clock and in the right-click menu. Nothing is installed without your consent.
- **Phone**: *Download* opens the file in the browser; then open it to install (the first time, Android asks you to let the browser install apps). The app never installs anything by itself, because Google Play Protect flags apps that do. If mouse control is off after an update, turn ScreenLink on again in Accessibility.

### Security
- Each direction has its own **6-digit code** (SHA-256 challenge/response: the code is never sent), one connection at a time, 1-minute lockout after 5 failures.
- **Controlling the PC is off by default** and only accepts local network addresses. Whoever knows the code can do anything on your PC: do not share it, and untick the box when you no longer need it.
- Traffic is **not encrypted**: home network only, no public Wi-Fi, never forward the port on your router.
- The phone accessibility service is powerful: turn it off when you do not use it.

### Limits
**Controlling the PC**
- Windows forbids ordinary programs to see or control the **lock screen**, the sign-in screen and **permission prompts**: use the PC itself. A PC locked from the phone is unlocked at the PC. Ctrl+Alt+Del is not possible.
- Windows run **as administrator** only obey if ScreenLinkPC is restarted as administrator (button provided).
- The PC must be on, with a session open and ScreenLinkPC running. The PC keeps playing its own sound.

**Viewing the phone**
- Protected content (banking apps, some videos) shows black; some apps forbid audio capture.
- Touches go through an accessibility service: swipes are a bit less smooth than with scrcpy.
- Android asks again for screen capture permission each time sharing starts.

Antivirus apps (AVG, Norton) may flag the APK (screen capture + accessibility, outside the Play Store): mark it as safe.

### Building
- Android: `android\build.ps1` (portable JDK, Gradle and Android SDK; toolchain path at the top of the script). The signing key `screenlink.jks` is not published (the APK is only signed if it exists).
- PC: `pc\build.ps1` (C# compiler shipped with Windows, no dependency). Icons: `tools\makeicon.ps1`.
- Tests without a phone: `tests\run.ps1` (gestures, link), `tests\telephone.ps1` (phone app on a simulated Android), `tests\fenetre.ps1` (PC window against a fake phone), `tests\maj.ps1` (PC update button; needs Python).

Protocols and project notes (in French): [LISEZMOI.md](LISEZMOI.md). GPL v3.
