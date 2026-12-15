# DeskSphere

<img src="src/DeskSphere.App/Resources/logo%20192-192.png" width="96" height="96" alt="Logo DeskSphere" align="right" />

> Un bureau, une ambiance. DeskSphere mémorise et restaure vos icônes de bureau Windows par profil et par bureau virtuel.

<p align="center">
  <img src="installer/AppScreenshot.png" width="720" alt="Capture d'écran de DeskSphere" />
</p>

## Le problème

Windows ne gère pas nativement les icônes de bureau par profil ni par bureau virtuel.  
Quand vous passez de "Travail" à "Perso" (Ctrl+Win+Flèches), toutes vos icônes restent mélangées sur le même bureau.

## Ce que fait DeskSphere

- **Chaque bureau virtuel a ses propres icônes et son propre fond d'écran** — basculez d'un bureau à l'autre, votre bureau personnalisé  vous attend.
- **Profils indépendants** — créez des profils (Travail, Jeux, Admin…) avec chacun son fond d'écran, ses icônes visibles et ses positions mémorisées.
- **Sans redémarrage d'Explorer** — les icônes apparaissent et disparaissent à la volée, aucune relance de session requise.
- **L'application vous suit** — quand vous changez de bureau virtuel, la fenêtre de DeskSphere bascule avec vous.

## Comment ça marche

DeskSphere ne redirige pas le dossier Bureau (Windows ignore les changements de registre à chaud). À la place, il déplace les fichiers d'icônes entre le bureau affiché et un espace de stockage caché par profil. Explorer voit le changement en direct.

## Barre des tâches custom (phases 2-4)

DeskSphere embarque sa propre barre des tâches, indépendante de la barre Windows et du script tiers d'épinglage précédemment utilisé (retiré). Onglet **Barre des tâches** :

- **Position** : bas, haut, gauche ou droite de l'écran (chaque moniteur en multi-écrans), avec zone de travail réservée sur l'écran principal (`SPI_SETWORKAREA`) — les fenêtres maximisées ne passent plus sous la barre ; la zone d'origine est restaurée à la désactivation et à la fermeture.
- **Formes** : Windows 11 (pleine largeur), dock flottant centré, pilule ou classique, avec aperçu immédiat.
- **Apparence** : couleur de fond et opacité réglables (50–100 %), réglages persistés dans `%LOCALAPPDATA%\DeskSphere\Taskbar\settings.json`.
- **Contenu** : boutons système (DeskSphere, Affichage des tâches), épinglés propres, fenêtres ouvertes détectées en direct (icônes, clic pour activer/réduire, fenêtre au premier plan surlignée), zone de notification clonée et horloge.
- **Applications épinglées propres (phase 3)** : épinglées depuis l'onglet (exe ou raccourci `.lnk`, cible résolue via le shell) ou par clic droit sur une fenêtre ouverte dans la barre ; aucun script tiers, aucune écriture dans le blob `Taskband` de Windows. L'indicateur sous l'icône reflète les fenêtres ouvertes correspondantes ; clic = lancer, activer ou réduire.
- **Aperçus au survol (phase 3)** : après 400 ms, miniatures DWM en direct des fenêtres de l'application (plusieurs fenêtres = plusieurs vignettes cliquables), positionnées selon le bord de la barre.
- **Masquage automatique (phase 3)** : la barre coulisse hors écran (bande de 2 px au bord, zone de travail libérée) et revient quand le curseur touche le bord ; elle reste affichée pendant le survol d'un aperçu.
- **Menus contextuels** : ouvrir, épingler/désépingler, réduire et fermer les fenêtres, directement depuis les boutons.
- **Disposition (phase 4)** : alignement des icônes à gauche ou centrées, épaisseur de la barre réglable (fine/normale/épaisse), boutons système désactivables individuellement (bouton DeskSphere, bouton Affichage des tâches qui ouvre les bureaux virtuels via `Win+Tab`).
- **Multi-écrans (phase 4)** : une barre par moniteur quand l'option « Afficher sur tous les écrans » est active (sinon écran principal seul) ; la zone de travail n'est réservée que sur l'écran principal, l'API système n'exposant pas d'équivalent par moniteur. Le masquage automatique est indépendant par écran, et la barre suit le bureau virtuel courant (déplacement via `IVirtualDesktopManager`).
- **Zone de notification clonée (phase 4)** : les boutons système natifs (icônes cachées, réseau, volume, batterie, Bluetooth…) sont localisés via UI Automation dans l'île XAML d'Explorer et clonés dans la barre DeskSphere par miniatures DWM du rectangle de chaque bouton ; clic = activation du bouton natif (pattern UIA, repli clic synthétique aux coordonnées du bouton natif), horloge = centre de notifications/calendrier Windows.

La barre est désactivée par défaut (opt-in). Limites actuelles : la barre Windows reste toujours visible en dessous (sa désactivation par l'installateur, avec restauration à la désinstallation, reste à faire), pas encore de glisser-déposer ni de jump lists.

## Démarrage rapide

1. Téléchargez la dernière version depuis les [Releases](../../releases).
2. Lancez DeskSphere, créez vos profils.
3. Liez chaque profil à un bureau virtuel Windows (ou laissez le lien automatique par position).
4. Organisez vos icônes une fois — DeskSphere s'en souvient.

## Installation

1. Téléchargez `DeskSphere-Setup-<version>.exe` depuis les [Releases](../../releases) et lancez-le.
2. Installation par utilisateur, sans droits administrateur (raccourcis au menu Démarrer, désinstalleur dans « Applications installées »). Le runtime .NET est inclus dans l'exe : rien à préparer, hormis Microsoft Edge WebView2 (déjà intégré à Windows 11), utilisé par les widgets.
3. Service Windows optionnel : son exécutable est installé dans le sous-dossier `service\`. Pour l'enregistrer (droits administrateur requis) :

   ```powershell
   sc.exe create DeskSphere.Service binPath= "<dossier d'installation>\service\DeskSphere.Service.exe" start= auto
   sc.exe start DeskSphere.Service
   ```

## Options de lancement

Lancement normal : DeskSphere démarre dans la zone de notification, restaure le dernier profil actif et se relance automatiquement à chaque ouverture de session (autorun utilisateur, sans droits administrateur). Une seule instance tourne par session.

## Prérequis

- **Windows 11** requis. Selon le build, certaines fonctions se dégradent proprement :
  - build 22621 et supérieur (incl. 24H2/25H2) : création, bascule et renommage automatiques des bureaux virtuels ;
  - build 22000 : énumération seule, bascule manuelle (Ctrl+Win+Flèches) avec synchronisation automatique du profil.

## Configuration

Deux niveaux, complémentaires :

### Réglages applicatifs — `appsettings.json`

Fichier optionnel livré à côté de l'exécutable (modifiable ; les valeurs absentes gardent leur défaut). Section `DeskSphere` :

| Réglage | Défaut | Effet |
|---|---|---|
| `Logging.RetentionDays` | `7` | Conservation des journaux locaux (jours) |
| `Ui.Theme` / `Ui.Accent` / `Ui.Bundle` | `Dark` / `#6366F1` / `Classique` | Apparence au premier lancement (voir META ci-dessous) |
| `Service.PipeName` | `DeskSphere.Service` | Nom du tube nommé du service Windows optionnel — identique côté agent et côté service |
| `Paths.DatabaseFile` | *(vide)* | Chemin explicite de la base SQLite ; vide = `%LOCALAPPDATA%\DeskSphere\Database\config.db` |

Des variables d'environnement préfixées `DESKSPHERE_` surchargent le fichier (ex. `DESKSPHERE_DESKSPHERE__LOGGING__RETENTIONDAYS=30`).

### Données de profil — base SQLite locale

Stockées sous `%LOCALAPPDATA%\DeskSphere\` (jamais dans un dossier synchronisé) :

- **Profils** : fond d'écran propre à chacun, dossier d'icônes dédié (`Desktops\<slug>`), liaison optionnelle à un bureau virtuel Windows (sinon lien par position) ;
- **Icônes** : visibilité par profil et positions mémorisées par écran et DPI ;
- **Préférences d'interface** (thème, accent…) : appliquées immédiatement et mémorisées en priorité sur les valeurs par défaut du fichier ci-dessus.

### Développement

Compilation et lancement via les tâches VS Code du dépôt (`build`, `run`) ; suite de tests : `dotnet test DeskSphere.sln`.

Créer une release (installeur `.exe` joint automatiquement) : pousser un tag de version sur GitHub — `git tag v1.2.0` puis `git push origin v1.2.0` — ou déclencher manuellement le workflow « Release » depuis l'onglet Actions. Un push ordinaire sur `main` lance seulement la CI (compilation + tests), sans créer de release.

## Stack

- **WPF** (.NET 8) pour l'interface
- **SQLite** pour la persistance des profils et des positions
- **COM Windows** (IVirtualDesktopManager) pour les bureaux virtuels

---

Fait avec ❤️ pour les utilisateurs de bureaux virtuels Windows 11.
