# Widgets — Bibliothèques et possibilités d'intégration

## Contexte

DeskSpherePro est une application WPF .NET 8 qui gère :
- un panneau d'édition du bureau (`DesktopSettingsPanel`)
- une barre des tâches custom (`CustomTaskbarWindow`)
- un aperçu du bureau (`DesktopPreviewControl`)
- des profils, fonds d'écran, icônes, notifications

Ce document recense les bibliothèques de widgets / gadgets trouvées sur GitHub compatibles avec ce stack, et évalue leurs possibilités d'intégration.

---

## 1. Widgets sur le bureau (overlay / gadgets)

### OwlWidgets (`snowy-owll/OwlWidgets`)
- **Description** : plateforme ouverte de widgets Windows (météo, moniteur système, trafic réseau, vitesse internet, taux de change, appareils Bluetooth). Les cartes vivent sur le bureau, au-dessus des icônes et sous les fenêtres, restent cliquables. Une carte peut être "toujours au premier plan".
- **Stack** : .NET 8 Desktop Runtime, WPF.
- **Extensibilité** : un widget est une bibliothèque .NET 8 WPF implémentant deux interfaces de `OwlWidgets.Contracts`, compilée dans un dossier `Widgets/`. L'application les découvre au démarrage.
- **Licence** : non précisée (à vérifier).
- **Pertinence DeskSpherePro** : élevée si l'on veut une plateforme extensible de widgets bureau avec découverte automatique de plugins.

### WidgX (`aaronbeckmann/WidgX`)
- **Description** : overlay de widgets modernes peint directement sur le papier peint (derrière icônes et fenêtres), avec designer visuel WYSIWYG (drag/resize, alignement snapped, guide-lignes). S'exécute depuis la zone de notification, sans droits administrateur.
- **Stack** : .NET 8 WPF.
- **Widgets inclus** : horloge, calendrier, météo + prévisions 5 jours, stats système (CPU/RAM/GPU/VRAM) avec jauges radiales animées, lecture en cours, batterie, todos, uptime.
- **Licence** : non précisée.
- **Pertinence DeskSpherePro** : très élevée. .NET 8 WPF natif, récent (juin 2026), designer visuel déjà intégré. Candidat idéal pour ajouter des widgets bureau à DeskSpherePro.

### Gizmos (`menees/Gizmos`)
- **Description** : moteur de widgets/gadgets/applets pour le bureau Windows, près du bord de l'écran. Remplacement des Windows Gadgets dépréciés. Écrit en C#/WPF.
- **Stack** : .NET Framework / .NET Core WPF.
- **Extensibilité** : hériter de `Menees.Gizmos.UserControl` pour créer ses propres gizmos.
- **Licence** : MIT (CharityWare — don demandé à une association).
- **Pertinence DeskSpherePro** : moyenne. Stack un peu plus âgé, mais approche légère (widgets en bord d'écran).

### Qidock (`qidock/qidock`)
- **Description** : dock style macOS, barre de widgets et widgets bureau pour Windows. Dossiers dédiés `Widgets/` et `DesktopWidgets/`.
- **Stack** : .NET 10 WPF.
- **Licence** : MIT.
- **Pertinence DeskSpherePro** : moyenne. .NET 10 (décalage avec .NET 8 du projet), mais intéressant pour l'aspect dock/barre de widgets.

### ToDo-Desktop-Widgets (`CodeWithGirish`)
- **Description** : widget To-Do toujours visible sur le bureau (derrière les fenêtres), UI glassmorphism, ajout/éditions/suppression de tâches, drag & drop, stockage JSON, démarrage avec Windows.
- **Stack** : .NET 8 WPF, `WindowChrome` + `AllowsTransparency`, embedding Win32 (`Progman` → `WorkerW`).
- **Licence** : non précisée.
- **Pertinence DeskSpherePro** : faible à moyenne. Widget mono-fonction (todo), mais utile comme exemple d'implémentation de widget bureau transparent.

---

## 2. Widgets spécifiques à la barre des tâches

### AetherBar (`Lehoangf/AetherBar`)
- **Description** : moteur de widgets pour la barre des tâches Windows. Embed audio visualizers, infos média, widgets live directement dans la taskbar via intégration Win32 natif.
- **Stack** : .NET 8 WPF (`net8.0-windows10.0.26100.0`), NAudio 2.3.0 (WASAPI loopback + FFT), Microsoft.Windows.CsWinRT (Windows.Media.Control), H.NotifyIcon.Wpf 2.3.2, WPF-UI 4.2.1.
- **Licence** : non précisée.
- **Pertinence DeskSpherePro** : élevée. Complémentaire au travail existant sur `CustomTaskbarWindow`. Permettrait d'ajouter des widgets live (lecteur média, visuel audio) dans la barre des tâches custom.

---

## 3. Contrôles dashboard / widgets UI (à intégrer dans des vues)

### WpfDashboardControl (`DustinBryant/WpfDashboardControl`)
- **Description** : contrôle dashboard permettant des widgets dynamiques et leur positionnement/déplacement. Inspiré des dashboards Azure DevOps Server. Solution contenant le contrôle custom à adapter.
- **Stack** : WPF.
- **Licence** : MIT.
- **Pertinence DeskSpherePro** : moyenne. Utile si l'on veut un système de widgets librement positionnables dans une vue dédiée.

### Oakrey.Wpf.Dashboard (NuGet)
- **Description** : jauges circulaires, graphiques temporels, histogrammes, marqueurs. Contrôles de visualisation de données réutilisables.
- **Stack** : .NET 10+ WPF.
- **Licence** : MIT.
- **Pertinence DeskSpherePro** : faible. .NET 10 (décalage), contrôles de visualisation plutôt que widgets bureau.

### FastCharts (`MabinogiCode/FastCharts`)
- **Description** : bibliothèque de graphiques haute performance pour WPF, rendu temps réel de gros datasets (10M+ points), MVVM prêt, downsampling.
- **Stack** : .NET 6/8 WPF.
- **Licence** : MIT.
- **Pertinence DeskSpherePro** : moyenne. Pour des widgets de monitoring système avec graphiques temps réel.

---

## 4. Possibilités d'intégration dans DeskSpherePro

### Option A — Widgets bureau (overlay sur papier peint)
**Bibliothèques recommandées** : WidgX, OwlWidgets, Gizmos.

Intégration possible :
- Créer une nouvelle vue dans `DesktopSettingsPanel` (onglet "Widgets") permettant d'activer/configurer des widgets bureau.
- Les widgets s'affichent via une fenêtre transparente WPF positionnée sur la couche papier peint (derrière les icônes, devant le fond d'écran), à l'image de ce que fait WidgX.
- Réutiliser l'infrastructure de profils existante : chaque profil peut avoir sa propre configuration de widgets.

### Option B — Widgets dans la barre des tâches
**Bibliothèque recommandée** : AetherBar.

Intégration possible :
- Étendre `CustomTaskbarWindow` pour héberger des widgets live (lecteur média, visualiseur audio, stats CPU/RAM).
- Réutiliser le système de pins d'applications existant pour ajouter des boutons de widgets à côté des icônes d'appli.

### Option C — Plateforme extensible de plugins widgets
**Bibliothèque recommandée** : OwlWidgets.

Intégration possible :
- Définir une interface `IDeskSphereWidget` dans `DeskSphere.Core` ou `DeskSphere.App`.
- Les widgets seraient des assemblies externes chargées depuis un dossier `Widgets/`, exactement comme le fait OwlWidgets avec `OwlWidgets.Contracts`.
- L'onglet Widgets du panneau d'édition listerait les widgets disponibles et permettrait de les activer/désactiver par profil.

---

## 5. Recommandation

Pour DeskSpherePro, l'approche la plus cohérente est :

1. **Court terme** : s'inspirer de **WidgX** pour l'implémentation de widgets bureau (overlay transparent sur le papier peint, designer de placement) et de **AetherBar** pour les widgets live dans la taskbar.
2. **Moyen terme** : définir une interface de plugin widget interne (à la manière d'**OwlWidgets**) pour permettre l'ajout de widgets tiers sans recompiler l'application.

Aucune de ces bibliothèques n'est un package NuGet "clé en main" directement référençable : ce sont des projets sources à adapter ou à intégrer en tant que sous-modules / copies de code dans le solution DeskSpherePro.

---

## 6. Liens

- OwlWidgets : https://github.com/snowy-owll/OwlWidgets
- WidgX : https://github.com/aaronbeckmann/WidgX
- Gizmos : https://github.com/menees/Gizmos
- Qidock : https://github.com/qidock/qidock
- AetherBar : https://github.com/Lehoangf/AetherBar
- WpfDashboardControl : https://github.com/DustinBryant/WpfDashboardControl
- Oakrey.Wpf.Dashboard : https://www.nuget.org/packages/Oakrey.Wpf.Dashboard
- FastCharts : https://github.com/MabinogiCode/FastCharts
- ToDo-Desktop-Widgets : https://github.com/CodeWithGirish/ToDo-Deskstop-Widgets
