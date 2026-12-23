using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DeskSphere.App.Localization;
using DeskSphere.App.Taskbar;
using DeskSphere.Core;
using DeskSphere.Core.Localization;
using DeskSphere.Core.Taskbar;
using DeskSphere.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Win32;

namespace DeskSphere.App;

public partial class MainWindow : Window
{
    private readonly DeskStore _store;
    private readonly VirtualDesktopService _virtualDesktops;
    private readonly IconLayoutService _icons;
    private readonly IconVisibilityService _iconVisibility;
    private readonly DesktopFolderService _folders;
    private readonly AutomationRunner _runner;
    private readonly TaskbarHost _taskbarHost;
    /// <summary>Réglages de barre affichés dans l'onglet = ceux du profil SÉLECTIONNÉ dans la liste (édition).</summary>
    private TaskbarSettings _taskbarSettings = TaskbarSettings.Default();
    /// <summary>Réglages de notifications affichés dans l'onglet = ceux du profil SÉLECTIONNÉ dans la liste (édition).</summary>
    private NotificationSettings _notificationSettings = NotificationSettings.Default();
    /// <summary>Slug du profil en cours d'édition dans l'onglet barre (null = globaux).</summary>
    private string? _taskbarProfileSlug;
    /// <summary>Réglages de barre du profil ACTIF, réellement appliqués à l'écran par l'hôte.</summary>
    private TaskbarSettings _activeTaskbarSettings = TaskbarSettings.Default();
    /// <summary>Slug du profil actif dont la barre est affichée (null = globaux) : détecte les bascules.</summary>
    private string? _activeTaskbarSlug;
    /// <summary>True une fois les réglages actifs réellement chargés (évite de cloner les défauts au démarrage).</summary>
    private bool _activeTaskbarLoaded;
    private static readonly int[] TaskbarOpacityChoices = { 50, 70, 85, 100 };
    // Épaisseurs proposées (DIP) : Fine / Normale / Épaisse — ordre = ComboBox XAML.
    private static readonly double[] TaskbarThicknessChoices = { 36, 44, 56, 72, 88, 104 };
    // Longueurs proposées (% de largeur écran) — ordre = ComboBox XAML.
    private static readonly int[] TaskbarLengthChoices = { 50, 65, 75, 85, 100 };
    private static readonly string[] TaskbarColorChoices =
    {
        // Row 1: Dark neutrals & blues
        "#101828", "#1E1E2E", "#232733", "#1D4ED8",
        // Row 2: Purples & pinks
        "#6D28D9", "#9333EA", "#C026D3", "#DB2777",
        // Row 3: Cyans, teals, greens
        "#0E7490", "#0D9488", "#14532D", "#166534",
        // Row 4: Warm & light
        "#B45309", "#C2410C", "#F8FAFC", "#E2E8F0",
    };
    private readonly SwitchOrchestrator _orchestrator;
    private readonly TrayAgent _tray;
    private readonly GestionnaireCollisionIcônesBarre _gestionnaireCollision;
    private readonly ServiceVisibilitéIcônesEnDirect _serviceVisibilité;
    private AddToProfilePipeServer? _addToProfileServer;
    private readonly DispatcherTimer _vdSyncTimer;
    private readonly DispatcherTimer _layoutCaptureTimer;
    private WindowState _lastWindowState = WindowState.Normal;
    // État capture continue (voir ContinuousLayoutCapture_Tick)
    private string? _contCaptureActiveId;
    private string? _contCaptureLastKey;
    private int _contCaptureStablePolls;
    private DateTime _contCaptureSuppressUntil = DateTime.MinValue;
    private DateTime _contCaptureNextProbeUtc = DateTime.MinValue;
    private DateTime _lastIconCatalogScanUtc = DateTime.MinValue;
    private bool _catalogLoadQueued;
    private bool _contCaptureAutoWarned;
    private bool _contCaptureIncompleteWarned;
    private readonly System.Collections.Generic.Dictionary<string, System.Windows.Media.ImageSource?> _iconImageCache =
        new(StringComparer.OrdinalIgnoreCase);
    private Guid? _lastSeenVdId;
    /// <summary>GUID VD du profil au moment de son chargement dans l'écran. Si l'objet courant
    /// n'a pas été modifié depuis (== cette valeur), la base fait foi à l'enregistrement :
    /// évite d'écraser un lien créé entre-temps dans l'onglet Bureaux virtuels (bug réel observé).</summary>
    private Guid? _loadedVdGuid;
    private DesktopProfile? _selected;
    private string _currentTheme = "Dark";
    private string _currentBundle = "Classique";
    private bool _isSettingsOpen;
    private bool _isStateOpen;
    private bool _isProfileOpen;
    private bool _isDesktopSettingsOpen;
    public ObservableCollection<WallpaperItem> AvailableWallpapers { get; } = new();

    // DwmSetWindowAttribute pour colorer la barre de titre (Windows 10 2004+ / 11)
    private const int DWMWA_CAPTION_COLOR = 35;
    private const int DWMWA_BORDER_COLOR = 34;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref uint attrValue, int attrSize);


    public MainWindow()
    {
        InitializeComponent();

        SettingsOverlay.CloseRequested += (_, _) => CloseSettingsPanel();
        SettingsOverlay.ThemeSelected += ApplyThemePublic;
        SettingsOverlay.AccentSelected += ApplyAccentColorPublic;
        SettingsOverlay.BundleSelected += bundle =>
        {
            ApplyBundlePublic(bundle);
            SyncSettingsOverlay();
        };
        SettingsOverlay.LanguageSelected += code =>
        {
            Loc.SetLanguage(code);
            SetLanguageMeta(code);
            FlowDirection = Loc.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        };

        StateOverlay.CloseRequested += (_, _) => CloseStatePanel();
        StateOverlay.RefreshRequested += (_, _) => RefreshStateOverlay();
        StateOverlay.ClearLogsRequested += (_, _) =>
        {
            FileLog.ClearToday();
            RefreshStateOverlay();
            SetStatus("Journaux effacés.");
        };

        ProfileOverlay.CloseRequested += (_, _) => CloseProfilePanel();
        ProfileOverlay.SaveRequested += (name, isCreation) =>
        {
            if (isCreation)
            {
                if (CreateNewProfile(name))
                    CloseProfilePanel();
            }
            else
            {
                if (TrySaveProfile(name))
                    CloseProfilePanel();
            }
        };
        ProfileOverlay.SwitchRequested += (_, _) =>
        {
            if (_selected is not null && _orchestrator.SwitchTo(_selected))
                SelectProfileBySlug(_selected.Slug);
            CloseProfilePanel();
        };
        ProfileOverlay.DeleteRequested += (_, _) =>
        {
            DeleteProfileFromProfile_Click(this, new RoutedEventArgs());
            CloseProfilePanel();
        };

        DesktopPreview.WallpaperClicked += (_, _) => OpenDesktopSettingsPanel(DesktopSettingsPanel.ViewMode.Wallpaper);
        DesktopPreview.IconsClicked += (_, _) => OpenDesktopSettingsPanel(DesktopSettingsPanel.ViewMode.Icons);
        DesktopPreview.TaskbarClicked += (_, _) => OpenDesktopSettingsPanel(DesktopSettingsPanel.ViewMode.Taskbar);
        DesktopPreview.NotificationsClicked += (_, _) => OpenDesktopSettingsPanel(DesktopSettingsPanel.ViewMode.Notifications);
        DesktopSettingsOverlay.CloseRequested += (_, _) => CloseDesktopSettingsPanel();

        DesktopPreview.TaskbarOrderChanged += order =>
        {
            if (!IsPreviewShowingActiveProfile()) return;
            ApplyPreviewTaskbarOrder(order);
        };
        DesktopPreview.TaskbarPlacementChanged += (token, x, y) =>
        {
            if (!IsPreviewShowingActiveProfile()) return;
            ApplyPreviewTaskbarPlacement(token, x, y);
        };

        // Colore la barre de titre avec l'accent actuel
        ApplyWindowCaptionColor();

        // Icône haute résolution pour l'application (fenêtre + barre des tâches Windows) :
        // Resources\icon.png (même source que l'icône de zone de notification, cf. TrayAgent).
        // Le XAML reste en repli sur logo 192-192.png si ce chargement échoue.
        try
        {
            var uri = new Uri("pack://application:,,,/Resources/icon.png");
            var bmp = new BitmapImage(uri);
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            this.Icon = bmp;
        }
        catch { /* garde l'icône définie dans le XAML */ }

        // Services résolus depuis le conteneur DI (1.3) ; repli new() si le conteneur est absent
        // (instanciation hors App.OnStartup, ex. aperçus/tests d'UI).
        var di = App.Services;
        _store = di?.GetService<DeskStore>() ?? new DeskStore();
        _virtualDesktops = di?.GetService<VirtualDesktopService>() ?? new VirtualDesktopService();
        _icons = di?.GetService<IconLayoutService>() ?? new IconLayoutService();
        _iconVisibility = di?.GetService<IconVisibilityService>() ?? new IconVisibilityService();
        _folders = di?.GetService<DesktopFolderService>() ?? new DesktopFolderService();
        _runner = di?.GetService<AutomationRunner>() ?? new AutomationRunner(_store);
        LoadAvailableWallpapers();
        var appHandle = new WindowInteropHelper(this).EnsureHandle();
        // Exposer la fenêtre principale comme bouton running dans la barre custom.
        // (WPF utilise une classe générée GUID : on identifie la fenêtre par handle.)
        RunningWindowTracker.SetIncludedOwnWindow(appHandle);
        RunningWindowTracker.OwnWindowRestored += EnsureWindowRestored;
        _orchestrator = new SwitchOrchestrator(_store, _virtualDesktops, _runner, appHandle);
        _runner.Orchestrator = _orchestrator;
        _gestionnaireCollision = new GestionnaireCollisionIcônesBarre();
        _serviceVisibilité = new ServiceVisibilitéIcônesEnDirect(_store, _orchestrator);

        _tray = new TrayAgent(
            profiles: () => _store.ListProfiles(),
            switchTo: p => Dispatcher.Invoke(() =>
            {
                if (_orchestrator.SwitchTo(p)) SelectProfileBySlug(p.Slug);
            }),
            showWindow: ShowFromTray,
            exitApp: () => Dispatcher.Invoke(() =>
            {
                App.ForceExit = true;
                Application.Current.Shutdown();
            }));

        // Barre des tâches custom (phases 2-3) : opt-in, réglages persistés en JSON.
        // Dispose à la fermeture de la fenêtre principale (restaure la zone de travail).
        // Le second callback persiste les épinglages modifiés depuis la barre elle-même
        // (menus contextuels), en différé pour ne pas reconstruire la barre pendant son clic.
        // Chaque profil a SA barre (comme ses icônes et son fond d'écran) :
        // l'actif est appliqué à l'écran ; l'édité (onglet) suit la sélection
        // dans la liste — configurer un profil non actif range ses réglages
        // dans SON fichier et les applique à son activation.
        _activeTaskbarSettings = LoadTaskbarSettingsForProfile(ActiveProfileSlug());
        _activeTaskbarSlug = _activeTaskbarSettings.ProfileSlug;
        _activeTaskbarLoaded = true;
        _taskbarSettings = _activeTaskbarSettings;
        _taskbarProfileSlug = _activeTaskbarSlug;
        _taskbarHost = new TaskbarHost(() =>
        {
            if (!IsVisible)
            {
                ShowFromTray();
                return;
            }

            var hwnd = new WindowInteropHelper(this).EnsureHandle();
            RunningWindowTracker.ActivateOrMinimize(hwnd);
        }, () => Dispatcher.BeginInvoke(new Action(PersistActiveTaskbarSettings)), _virtualDesktops);
        _taskbarHost.Apply(_activeTaskbarSettings);

        // Décaler les icônes qui seraient dans la zone réservée de la taskbar au démarrage.
        var startupProfileId = ActiveProfileId();
        if (startupProfileId is not null)
            AppliquerRésolutionCollision(startupProfileId);

        Closed += (_, _) => _taskbarHost.Dispose();

        // Synchro bidirectionnelle type WorkTop : si l'utilisateur change de bureau
        // virtuel Windows (Ctrl+Win+Flèches — raccourci système non interceptable),
        // le profil lié/positionnel est appliqué. Polling 200 ms du bureau courant
        // (appel COM interne léger, probing mis en cache) : latence ≤ 0,2 s, perçu
        // comme simultané, et détection au plus tôt pour la capture de sécurité du
        // profil sortant (écran pas encore retourné par Explorer) ; l'enregistrement
        // aux notifications internes reste une phase ultérieure. Le déclenchement
        // reste « sur changement de bureau » : appliquer un profil non lié via l'app
        // ne se fait pas combattre au tick suivant.
        _vdSyncTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _vdSyncTimer.Tick += VirtualDesktopSync_Tick;
        _vdSyncTimer.Start();

        // Capture CONTINUE des positions (250 ms) : un arrangement déplacé à la souris est
        // persisté en ~0,5 s, sans dépendre d'une capture au moment de la
        // bascule — moment racé quand la bascule vient de Ctrl+Win+Flèches (Explorer a
        // déjà présenté la vue du bureau entrant). Débouncée (stable sur 2 ticks) et
        // suspendue pendant les restaurations et au moins 13 s après la bascule pour
        // éviter de sauvegarder un état transitoire d'Explorer.
        _layoutCaptureTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _layoutCaptureTimer.Tick += ContinuousLayoutCapture_Tick;
        _layoutCaptureTimer.Start();

        try
        {
            // État hérité (registre -> dossier de profil) : réparer AVANT tout staging,
            // sinon Explorer continuerait d'afficher l'ancien dossier résolu à la session.
            bool repaired = _orchestrator.RepairLegacyDesktopFolder();
            string? activeAtStart = ActiveProfileId();
            _iconVisibility.ScanCatalog(_store, activeAtStart);
            if (activeAtStart is not null)
            {
                var activeProfile = _store.GetProfile(activeAtStart);
                if (activeProfile is not null)
                {
                    // Positions actuelles = disposition du profil actif : on la mémorise
                    // avant staging, puis on la réapplique aux icônes restantes/restituées.
                    if (_store.LoadIconLayout(activeProfile.Id).Count == 0)
                        CaptureLayoutTo(activeProfile);
                    var sync = _iconVisibility.ReconcileProfile(_store, activeProfile);
                    string? displayed = _folders.GetCurrentDesktopFolder();
                    if (displayed is not null) _folders.RefreshDesktopView(displayed);
                    var layout = _store.LoadVisibleIconLayout(activeProfile.Id);
                    int placed = layout.Count > 0 ? _icons.Restore(layout) : 0;
                    if (layout.Count > 0 && placed != layout.Count) _orchestrator.BlockLayoutCapture();
                    if (repaired || sync.StagedShown > 0 || sync.StagedHidden > 0 || placed > 0)
                        FileLog.Write("icons", $"Démarrage : profil actif réconcilié ({sync.Detail}), positions {placed}/{layout.Count}");
                }
            }
        }
        catch (Exception ex) { FileLog.Write("icons", $"Initialisation icônes échouée : {ex.Message}"); }

        RefreshProfiles();
        if (ActiveProfileId() is { } activeId && _store.GetProfile(activeId) is { } selectedActiveProfile)
            SelectProfileBySlug(selectedActiveProfile.Slug);
        RefreshState();
        Loaded += (_, _) => RefreshState();

        // Restauration : WPF peut garder IsVisible=false après un minimiser/restaurer
        // (ShowWindow externe ou bouton running). On resynchronise avant de dessiner.
        StateChanged += OnWindowStateChanged;
        Activated += (_, _) =>
        {
            if (_lastWindowState == WindowState.Minimized && !IsVisible)
                EnsureWindowRestored();
        };

        // Initialisation des paramètres affichés (choix sauvegardé, défaut sombre / indigo)
        string savedTheme = _store.GetMeta("ui.theme") ?? App.Options?.Ui.Theme ?? "Dark";
        string savedAccent = _store.GetMeta("ui.accent") ?? App.Options?.Ui.Accent ?? "#6366F1";
        _currentTheme = savedTheme;

        ApplyTheme(savedTheme);
        ApplyAccentColor(savedAccent);

        // Langue : META (durable) > options > culture Windows
        string? savedLang = _store.GetMeta("ui.language");
        Loc.SetLanguage(AppCulture.Resolve(savedLang, App.Options?.Ui.Language));
        // Appliquer RTL au démarrage si l'arabe est déjà sélectionné
        FlowDirection = Loc.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

        string savedBundle = _store.GetMeta("ui.bundle") ?? App.Options?.Ui.Bundle ?? "Classique";
        _currentBundle = savedBundle;
        if (Bundles.ContainsKey(savedBundle)) ApplyBundle(savedBundle);

        // Raccourcis « Envoyer vers » désactivés pour l'instant : on ne crée plus le lot.
        SyncSendToShortcuts();

        // Demandes --add-to-profile des instances secondaires (raccourcis « Envoyer vers ») :
        // exécutées sur ce thread UI, réponse renvoyée au lanceur par le serveur pipe.
        _addToProfileServer = new AddToProfilePipeServer(
            request => Dispatcher.Invoke(() => HandleAddToProfileRequest(request)));
        Closed += (_, _) =>
        {
            _addToProfileServer?.Dispose();
            _addToProfileServer = null;
            RunningWindowTracker.OwnWindowRestored -= EnsureWindowRestored;
        };

        // Lancement à froid depuis un raccourci « Envoyer vers » : traiter la demande puis
        // masquer la fenêtre (l'agent continue en tray, confirmation par bulle).
        if (App.PendingAddToProfileRequest is { } pendingAdd)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                var outcome = HandleAddToProfileRequest(pendingAdd);
                FileLog.Write("sendto", outcome.Ok
                    ? $"Ajout au démarrage traité : {outcome.Message}"
                    : $"Ajout au démarrage échoué : {outcome.Message}");
                Hide();
            }), DispatcherPriority.Loaded);
        }
    }

    /// <summary>Restaure la fenêtre cachée et la réactive après sa première frame WPF.</summary>
    private void ShowFromTray()
    {
        try
        {
            void Restore()
            {
                FileLog.Write("window", $"Restauration demandée depuis le tray : IsVisible={IsVisible}, Visibility={Visibility}, State={WindowState}");
                if (!IsVisible) Show();
                WindowState = WindowState.Normal;

                var hwnd = new WindowInteropHelper(this).EnsureHandle();
                ShowWindow(hwnd, SW_RESTORE);
                Activate();
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    try
                    {
                        UpdateLayout();
                        InvalidateVisual();
                        Activate();
                        FileLog.Write("window", $"Fenêtre restaurée depuis le tray : IsVisible={IsVisible}, hwnd={hwnd}");
                    }
                    catch (Exception ex)
                    {
                        FileLog.Write("window", $"Activation après restauration échouée : {ex}");
                    }
                }), DispatcherPriority.ApplicationIdle);
            }

            if (Dispatcher.CheckAccess()) Restore();
            else Dispatcher.BeginInvoke((Action)Restore, DispatcherPriority.Send);
        }
        catch (Exception ex)
        {
            FileLog.Write("window", $"Restauration depuis le tray échouée : {ex}");
        }
    }

    /// <summary>
    /// Après une restauration (surtout via ShowWindow externe du bouton running),
    /// WPF peut garder IsVisible=false alors que le HWND est visible : on resynchronise
    /// la visibilité et on force un redessin pour éviter un fenêtre noire/utilisable nullement.
    /// </summary>
    private void EnsureWindowRestored()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(EnsureWindowRestored));
            return;
        }
        if (!IsLoaded) return;

        try
        {
            if (!IsVisible)
            {
                Visibility = Visibility.Visible;
                Show();
            }
            if (WindowState != WindowState.Normal) WindowState = WindowState.Normal;

            Activate();
            UpdateLayout();
            InvalidateVisual();
            FileLog.Write("window", $"Fenêtre resynchronisée après restauration : IsVisible={IsVisible}, State={WindowState}");
        }
        catch (Exception ex)
        {
            FileLog.Write("window", $"Resynchronisation après restauration échouée : {ex}");
        }
    }

    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        bool wasMinimized = _lastWindowState == WindowState.Minimized;
        _lastWindowState = WindowState;
        if (wasMinimized && WindowState == WindowState.Normal && !IsVisible)
            EnsureWindowRestored();
    }

    private const int SW_RESTORE = 9;

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hwnd, int command);

    // ---------- Profils ----------

    private void RefreshProfiles()
    {
        string? selectedId = _selected?.Id;
        var profiles = _store.ListProfiles();
        ProfilesList.ItemsSource = profiles;
        if (profiles.Count > 0)
        {
            int selectedIndex = profiles.ToList().FindIndex(p => p.Id == selectedId);
            ProfilesList.SelectedIndex = selectedIndex >= 0 ? selectedIndex : 0;
        }
    }

    private void ProfilesList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _selected = ProfilesList.SelectedItem as DesktopProfile;
        if (_selected is null)
        {
            RefreshWallpaperBadge();
            RefreshDesktopPreview();
            return;
        }
        _loadedVdGuid = _selected?.VirtualDesktopGuid;
        QueueCatalogLoad();
        RefreshWallpaperBadge();
        // Charger les réglages de barre du profil sélectionné pour l'aperçu
        // (chaque profil a sa propre barre, éventuellement en position latérale).
        _taskbarSettings = string.Equals(_selected.Slug, _activeTaskbarSlug, StringComparison.Ordinal)
            ? _activeTaskbarSettings
            : LoadTaskbarSettingsForProfile(_selected.Slug);
        if (_isDesktopSettingsOpen)
            DesktopSettingsOverlay.SyncTaskbarSettings(_taskbarSettings);
        RefreshDesktopPreview();
    }

    /// <summary>
    /// Recharge le catalogue d'icônes en différé (Background), en fusionnant les
    /// demandes rapprochées : cliquer vite dans la sidebar ne relance pas N
    /// chargements synchrones qui bloquent le thread UI.
    /// </summary>
    private void QueueCatalogLoad()
    {
        if (_catalogLoadQueued) return;
        _catalogLoadQueued = true;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            _catalogLoadQueued = false;
            try { LoadIconCatalog(); }
            catch (Exception ex) { FileLog.Write("icons", $"Chargement différé du catalogue échoué : {ex.Message}"); }
        }), DispatcherPriority.Background);
    }

    private void SwitchProfileFromList_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not DesktopProfile profile) return;
        ProfilesList.SelectedItem = profile;
        if (_orchestrator.SwitchTo(profile)) SelectProfileBySlug(profile.Slug);
    }

    private void DeleteProfileFromList_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not DesktopProfile profile) return;
        if (_store.ListProfiles().Count <= 1) return;
        bool vdKept = PurgeProfile(profile);
        _selected = null;
        RefreshProfiles();
        ProfilesList.SelectedIndex = ProfilesList.Items.Count > 0 ? 0 : -1;
        SetStatus(vdKept
            ? Loc.Format("Status_ProfileDeletedVdKeptFormat", profile.Name)
            : Loc.Format("Status_ProfileDeletedForeverFormat", profile.Name));
    }

    private void SwitchProfileFromProfile_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is null) return;
        if (_orchestrator.SwitchTo(_selected)) SelectProfileBySlug(_selected.Slug);
    }

    private void DeleteProfileFromProfile_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is null) return;
        if (_store.ListProfiles().Count <= 1) return;
        string name = _selected.Name;
        bool vdKept = PurgeProfile(_selected);
        _selected = null;
        RefreshProfiles();
        ProfilesList.SelectedIndex = ProfilesList.Items.Count > 0 ? 0 : -1;
        SetStatus(vdKept
            ? Loc.Format("Status_ProfileDeletedVdKeptFormat", name)
            : Loc.Format("Status_ProfileDeletedForeverFormat", name));
    }

    private void MoreOptionsProfileFromList_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is DesktopProfile profile)
        {
            SelectProfileBySlug(profile.Slug);
            OpenProfilePanel(isCreationMode: false);
        }
    }

    private void NewProfile_Click(object sender, RoutedEventArgs e)
    {
        OpenProfilePanel(isCreationMode: true);
    }

    private string GenerateDefaultNewProfileName()
    {
        _store.PurgeDeletedProfiles();
        string baseName = Loc.Get("Profile_NewName");
        string slug = DeskPaths.Slugify(baseName);
        string candidate = slug;
        int n = 2;
        while (_store.GetProfile(candidate) is not null)
            candidate = $"{slug}-{n++}";
        return n == 2 && candidate == slug ? baseName : $"{baseName} {n - 1}";
    }

    private bool CreateNewProfile(string rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName))
        {
            SetStatus(Loc.Get("Status_EmptyName"));
            return false;
        }

        _store.PurgeDeletedProfiles();
        string name = rawName.Trim();
        string slug = SlugForName(name, selfId: "", selfSlug: "");

        var profile = new DesktopProfile
        {
            Name = name,
            Slug = slug,
            DesktopFolderPath = DeskPaths.DesktopFolderForSlug(slug),
            SortOrder = _store.ListProfiles().Count,
        };
        Directory.CreateDirectory(profile.DesktopFolderPath);
        _store.UpsertProfile(profile);
        _store.Audit("profile.created", JsonSerializer.Serialize(new { profile.Id, profile.Slug }));
        RefreshProfiles();
        SyncSendToShortcuts();
        SelectProfileBySlug(slug);
        SetStatus(Loc.Format("Status_ProfileCreatedFormat", profile.Name));
        return true;
    }

    private void DeleteProfile_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is null) { SetStatus(Loc.Get("Status_SelectProfileToDelete")); return; }
        string name = _selected.Name;
        bool vdKept = PurgeProfile(_selected);
        _selected = null;
        RefreshProfiles();
        ProfilesList.SelectedIndex = ProfilesList.Items.Count > 0 ? 0 : -1;
        SetStatus(vdKept
            ? Loc.Format("Status_ProfileDeletedVdKeptFormat", name)
            : Loc.Format("Status_ProfileDeletedForeverFormat", name));
    }

    /// <summary>
    /// Supprime définitivement un profil : retire le bureau virtuel Windows lié (familles
    /// 22621+), supprime l'enregistrement en base (réglages, layouts d'icônes),
    /// les dossiers physiques du slug (Desktops\ et HiddenIcons\) et le fond d'écran possédé
    /// devenu inutilisé. Retourne true si un bureau virtuel lié existait mais n'a pas pu
    /// être retiré de Windows (l'utilisateur est alors prévenu par le statut).
    /// </summary>
    private bool PurgeProfile(DesktopProfile profile)
    {
        string? slug = profile.Slug;
        string? folder = profile.DesktopFolderPath;
        string? wallpaper = profile.WallpaperPath;

        // 1) Bureau virtuel Windows lié : le retirer avant les données (best-effort).
        bool vdKept = false;
        if (profile.VirtualDesktopGuid is { } vdGuid && vdGuid != Guid.Empty)
        {
            bool removed = _virtualDesktops.TryRemoveDesktop(vdGuid);
            FileLog.Write("profile", removed
                ? $"Bureau virtuel {vdGuid} du profil {profile.Name} retiré de Windows"
                : $"Bureau virtuel {vdGuid} du profil {profile.Name} NON retiré de Windows");
            vdKept = !removed;
        }

        // 2) Suppression définitive en base (supprime le profil + ses layouts d'icônes, libère le slug).
        _store.DeleteProfilePermanently(profile.Id);
        _store.Audit("profile.purged", JsonSerializer.Serialize(new { profile.Id, slug }));

        // 3) Dossiers physiques du slug : Desktops\{slug} (chemin stocké inclus) et HiddenIcons\{slug}.
        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(folder)) folders.Add(folder);
        if (!string.IsNullOrWhiteSpace(slug))
        {
            folders.Add(DeskPaths.DesktopFolderForSlug(slug));
            folders.Add(DeskPaths.HiddenIconsFolderForSlug(slug));
        }
        foreach (string dir in folders)
        {
            if (!Directory.Exists(dir)) continue;
            try
            {
                Directory.Delete(dir, recursive: true);
                FileLog.Write("profile", $"Dossier de données supprimé : {dir}");
            }
            catch (Exception ex)
            {
                FileLog.Write("profile", $"Échec suppression dossier {dir} : {ex.Message}");
            }
        }

        // 3bis) Réglages de barre du profil : supprimer son fichier dédié.
        if (!string.IsNullOrWhiteSpace(slug))
        {
            try
            {
                string settingsPath = TaskbarSettingsStore.GetPathForProfile(slug);
                if (File.Exists(settingsPath))
                {
                    File.Delete(settingsPath);
                    FileLog.Write("profile", $"Réglages de barre du profil supprimés : {settingsPath}");
                }
            }
            catch (Exception ex)
            {
                FileLog.Write("profile", $"Échec suppression réglages de barre {slug} : {ex.Message}");
            }
        }

        // 4) Fond d'écran possédé (copie sous Wallpapers\) que plus aucun profil n'utilise.
        if (!string.IsNullOrWhiteSpace(wallpaper)
            && wallpaper.StartsWith(DeskPaths.WallpapersDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            && File.Exists(wallpaper)
            && !_store.ListProfiles().Any(p => string.Equals(p.WallpaperPath, wallpaper, StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                File.Delete(wallpaper);
                FileLog.Write("profile", $"Fond d'écran possédé supprimé : {wallpaper}");
            }
            catch (Exception ex)
            {
                FileLog.Write("profile", $"Échec suppression fond d'écran {wallpaper} : {ex.Message}");
            }
        }

        // Les raccourcis « Envoyer vers » sont numérotés par position : régénérer le lot.
        SyncSendToShortcuts();
        return vdKept;
    }

    /// <summary>
    /// Slug déduit du nom, dédupliqué (-2, -3…) si un autre profil le porte déjà en base
    /// OU si un dossier résiduel (Desktops\ ou HiddenIcons\) existe déjà à ce slug :
    /// sinon le renommage de dossiers échouerait et le nom ne serait jamais enregistré.
    /// </summary>
    private string SlugForName(string name, string selfId, string selfSlug)
    {
        string candidate = DeskPaths.Slugify(name);
        string baseSlug = candidate;
        int n = 2;

        bool Taken(string slug)
        {
            var existing = _store.GetProfile(slug);
            if (existing is not null && existing.Id != selfId) return true;
            if (!string.Equals(slug, selfSlug, StringComparison.OrdinalIgnoreCase) &&
                (Directory.Exists(DeskPaths.DesktopFolderForSlug(slug)) ||
                 Directory.Exists(_iconVisibility.StashDirForSlug(slug))))
                return true;
            return false;
        }

        while (Taken(candidate))
            candidate = $"{baseSlug}-{n++}";
        return candidate;
    }

    private void SaveProfile_Click(object sender, RoutedEventArgs e) => _ = TrySaveProfile();

    /// <summary>Enregistre le profil depuis l'écran. Retourne false si l'enregistrement a échoué :
    /// les appelants (Appliquer, Lier un bureau) doivent alors ABANDONNER au lieu de basculer
    /// sur l'ancien profil — c'est ce qui « copiait » les icônes d'un profil mal renommé.</summary>
    private bool TrySaveProfile(string? overrideName = null)
    {
        if (_selected is null) { SetStatus(Loc.Get("Status_SelectProfile")); return false; }
        string rawName = overrideName ?? (_isProfileOpen ? ProfileOverlay.ProfileName : _selected.Name);
        if (string.IsNullOrWhiteSpace(rawName)) { SetStatus(Loc.Get("Status_EmptyName")); return false; }

        string newName = rawName.Trim();
        string newSlug = SlugForName(newName, _selected.Id, _selected.Slug);
        string oldSlug = _selected.Slug;
        bool slugChanged = !string.Equals(oldSlug, newSlug, StringComparison.OrdinalIgnoreCase);

        if (slugChanged)
        {
            // Le slug suit le nom : renommer aussi les dossiers du profil sur le disque.
            try { DeskPaths.RenameSlugFolders(DeskPaths.Root, oldSlug, newSlug); }
            catch (Exception ex)
            {
                FileLog.Write("profile", $"Renommage {_selected.Slug} -> {newSlug} refusé : {ex.Message}");
                SetStatus(Loc.Format("Status_ProfileFolderRenameFailedFormat", ex.Message));
                return false;
            }
            string oldComputed = DeskPaths.DesktopFolderForSlug(oldSlug);
            string newComputed = DeskPaths.DesktopFolderForSlug(newSlug);
            Directory.CreateDirectory(newComputed);
            if (string.Equals(_selected.DesktopFolderPath, oldComputed, StringComparison.OrdinalIgnoreCase))
                _selected.DesktopFolderPath = newComputed;
            _selected.Slug = newSlug;

            // La barre du profil suit le slug : déplacer son fichier de réglages
            // et réaligner l'objet chargé s'il s'agit du profil actif.
            try
            {
                string oldPath = TaskbarSettingsStore.GetPathForProfile(oldSlug);
                string newPath = TaskbarSettingsStore.GetPathForProfile(newSlug);
                if (File.Exists(oldPath))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(newPath)!);
                    File.Move(oldPath, newPath, overwrite: true);
                }
                if (string.Equals(_taskbarSettings.ProfileSlug, oldSlug, StringComparison.Ordinal))
                {
                    _taskbarSettings.ProfileSlug = newSlug;
                    TaskbarSettingsStore.Save(_taskbarSettings);
                }
                if (string.Equals(_taskbarProfileSlug, oldSlug, StringComparison.Ordinal))
                    _taskbarProfileSlug = newSlug;
                if (string.Equals(_activeTaskbarSettings.ProfileSlug, oldSlug, StringComparison.Ordinal))
                    _activeTaskbarSettings.ProfileSlug = newSlug;
                if (string.Equals(_activeTaskbarSlug, oldSlug, StringComparison.Ordinal))
                    _activeTaskbarSlug = newSlug;
            }
            catch (Exception ex)
            {
                FileLog.Write("profile", $"Déplacement des réglages de barre {oldSlug} -> {newSlug} échoué : {ex.Message}");
            }
        }

        _selected.Name = newName;
        // WallpaperPath is now set via the WallpaperSettingsDialog modal
        _selected.SettingsJson = "{}"; // la redirection du dossier Bureau par profil est abandonnée (voir orchestrateur)

        // Anti-écrasement du lien VD : si le GUID n'a pas été touché sur cet objet depuis
        // son chargement, celui en base (onglet Bureaux virtuels) fait foi.
        var dbCurrent = _store.GetProfile(_selected.Id);
        if (dbCurrent is not null && _selected.VirtualDesktopGuid == _loadedVdGuid)
            _selected.VirtualDesktopGuid = dbCurrent.VirtualDesktopGuid;

        try { _store.UpsertProfile(_selected); }
        catch (Exception ex)
        {
            FileLog.Write("profile", $"Enregistrement du profil {_selected.Slug} échoué : {ex.Message}");
            SetStatus(Loc.Format("Status_ProfileSaveFailedFormat", ex.Message));
            return false;
        }
        _loadedVdGuid = _selected.VirtualDesktopGuid;
        _store.Audit("profile.saved", JsonSerializer.Serialize(new { _selected.Id, _selected.Slug, slugChanged }));
        // Le libellé des raccourcis « Envoyer vers » contient le nom du profil : resynchroniser.
        SyncSendToShortcuts();

        // Le registre Bureau ne pointe plus jamais sur un dossier de profil : le renommage
        // du stash HiddenIcons\{slug} (fait plus haut) suffit, le prochain staging utilisera
        // le nouveau slug. (Si un état legacy pointait encore sur l'ancien dossier, la
        // réparation au prochain switch/démarrage le remettra sur le dossier d'origine.)

        // Sauvegarder un profil crée (si besoin) son bureau virtuel Windows lié, nommé
        // d'après le profil : plus de liaison manuelle dans un panneau séparé.
        string vdNote = EnsureLinkedVirtualDesktop(_selected);

        RefreshProfiles();
        string savedStatus = slugChanged
            ? Loc.Format("Status_ProfileSavedRenamedSlugFormat", oldSlug, newSlug)
            : Loc.Get("Status_ProfileSaved");
        SetStatus(string.IsNullOrEmpty(vdNote) ? savedStatus : savedStatus + " " + vdNote);
        return true;
    }

    /// <summary>
    /// Garantit au profil un bureau virtuel Windows lié valide, appelé à chaque sauvegarde :
    /// lien existant et présent dans Windows => renommage best-effort au nom du profil ;
    /// lien absent, périmé (bureau fermé dans Windows) ou déjà porté par un autre profil =>
    /// création d'un nouveau bureau virtuel, nommé d'après le profil, puis persistance du GUID.
    /// Builds dégradés (22000 : lecture seule) : création impossible, le profil reste sans lien
    /// (synchro positionnelle/manuelle) — journalisé, jamais d'échec de sauvegarde pour cela.
    /// Retourne une note de statut localisée quand un bureau vient d'être créé, sinon "".
    /// </summary>
    private string EnsureLinkedVirtualDesktop(DesktopProfile profile)
    {
        var status = _virtualDesktops.GetStatus();
        if (status.State == FeatureState.Unsupported)
        {
            FileLog.Write("profile", $"Pas de création de bureau virtuel pour « {profile.Name} » : {status.Detail}");
            return "";
        }

        var known = _virtualDesktops.EnumerateDesktopIds();
        Guid? guid = profile.VirtualDesktopGuid;
        bool ownedByOther = guid is { } g0
            && _store.ListProfiles().Any(p => p.Id != profile.Id && p.VirtualDesktopGuid == g0);

        if (guid is { } existing && known.Contains(existing) && !ownedByOther)
        {
            _virtualDesktops.TrySetDesktopName(existing, profile.Name); // best-effort
            return "";
        }

        if (!_virtualDesktops.TryCreateDesktop(out Guid created))
        {
            FileLog.Write("profile", $"Création du bureau virtuel pour « {profile.Name} » refusée (état {status.State})");
            if (guid is { } stale && !known.Contains(stale) && !ownedByOther)
            {
                // Bureau lié introuvable dans Windows : effacer le GUID périmé pour ne pas
                // tenter de le retirer à la suppression du profil.
                profile.VirtualDesktopGuid = null;
                _store.UpsertProfile(profile);
                if (_selected?.Id == profile.Id) _loadedVdGuid = null;
                FileLog.Write("profile", $"GUID bureau virtuel périmé {stale} de « {profile.Name} » effacé");
            }
            return "";
        }

        profile.VirtualDesktopGuid = created;
        _store.UpsertProfile(profile);
        if (_selected?.Id == profile.Id) _loadedVdGuid = created;
        bool named = _virtualDesktops.TrySetDesktopName(created, profile.Name);
        _store.Audit("virtualdesktop.created.onsave", JsonSerializer.Serialize(new { profile.Id, vd = created, named }));
        return named
            ? Loc.Format("Status_VdCreatedLinkedNamedFormat", created, profile.Name)
            : Loc.Format("Status_VdCreatedLinkedFormat", created);
    }

    private void SwitchProfile_Click(object sender, RoutedEventArgs e)
    {
        FileLog.Write("switch", $"Clic Basculer : _selected={_selected?.Name ?? "(null)"} (id={_selected?.Id ?? "(null)"})");
        if (_selected is null) { SetStatus(Loc.Get("Status_SelectProfileToApply")); return; }
        // Enregistre d'abord l'état courant de l'écran (nom/wallpaper) pour ne rien perdre.
        // Échec => on s'arrête : basculer sur l'ancien profil copierait ses icônes par-dessus.
        bool saved = TrySaveProfile();
        FileLog.Write("switch", $"TrySaveProfile pour « {_selected.Name} » : {(saved ? "OK" : "ÉCHEC")}");
        if (!saved) return;
        bool ok = _orchestrator.SwitchTo(_selected);
        FileLog.Write("switch", $"SwitchTo « {_selected.Name} » : {(ok ? "OK" : "ÉCHEC")}");
        LoadIconCatalog();
        SetStatus(ok ? Loc.Format("Status_ProfileAppliedFormat", _selected.Name) : Loc.Format("Status_ProfileApplyFailedFormat", _selected.Name));
        RefreshState();
    }

    // ---------- Icônes ----------

    private int CurrentDpi()
    {
        var source = PresentationSource.FromVisual(this);
        double scale = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
        return Math.Max(96, (int)Math.Round(96 * scale));
    }

    private static string LayoutKey(IEnumerable<IconLayoutItem> items) =>
        string.Join(";", items
            .OrderBy(i => i.ItemName, StringComparer.OrdinalIgnoreCase)
            .Select(i => $"{i.ItemName}@{i.MonitorId}:{i.Dpi}:{i.PosX},{i.PosY}"));

    private static bool HasDuplicateSnapshotNames(IEnumerable<IconLayoutItem> items) =>
        items.GroupBy(i => i.ItemName, StringComparer.OrdinalIgnoreCase).Any(group => group.Count() > 1);

    /// <summary>
    /// Capture continue des positions du profil ACTIF : si l'écran est stable (même
    /// disposition sur 2 ticks espacés de 250 ms), que son ensemble d'icônes est celui du
    /// profil actif, et qu'elle diffère de la base, la disposition est mémorisée.
    /// C'est elle qui rend « je déplace un icône, je change de profil, je reviens :
    /// tout est à sa place » — l'arrangement est déjà en base AVANT la bascule.
    /// Suspendue 13 s après un changement de profil actif (voir constructeur).
    /// Adaptive pacing : si le profil n'a pas encore de layout sauvegardé, la capture
    /// ne peut rien mémoriser (tous les noms d'icônes sont « étrangers » face à la
    /// visibilité globale), donc on évite le snapshot COM lourd et on repasse à 250 ms
    /// dès qu'un layout devient disponible. En conditions normales, le tick s'espace à 1 s
    /// quand rien ne change, ce qui évite la surcharge CPU perçue.
    /// </summary>
    private void ContinuousLayoutCapture_Tick(object? sender, EventArgs e)
    {
        try
        {
            string? activeId = ActiveProfileId();
            if (activeId is null)
            {
                _contCaptureNextProbeUtc = DateTime.UtcNow.AddMilliseconds(250);
                return;
            }
            if (!string.Equals(activeId, _contCaptureActiveId, StringComparison.Ordinal))
            {
                _contCaptureActiveId = activeId;
                _contCaptureSuppressUntil = DateTime.UtcNow.AddSeconds(13);
                _contCaptureLastKey = null;
                _contCaptureStablePolls = 0;
                _contCaptureNextProbeUtc = DateTime.UtcNow.AddMilliseconds(250);
                return;
            }
            // Adaptive pacing : en mode « vide » (pas de layout sauvegardé), le probe
            // s'espace à 1 s ; en mode plein (layout sauvegardé), à 250 ms.
            if (DateTime.UtcNow < _contCaptureNextProbeUtc) return;

            if (_orchestrator.IsLayoutSettling || _orchestrator.IsLayoutCaptureBlocked)
            {
                _contCaptureLastKey = null;
                _contCaptureStablePolls = 0;
                _contCaptureNextProbeUtc = DateTime.UtcNow.AddMilliseconds(250);
                return;
            }
            if (DateTime.UtcNow < _contCaptureSuppressUntil) return;

            var profile = _store.GetProfile(activeId);
            if (profile is null || profile.DeletedAt is not null)
            {
                _contCaptureNextProbeUtc = DateTime.UtcNow.AddMilliseconds(250);
                return;
            }

            // Bail early when there is no saved layout for this profile.
            // SnapshotAuto (trouver les icônes du bureau via COM) est lourd et,
            // face à la visibilité globale, tous les noms d'icônes apparaissent comme
            // "étrangers" — aucune capture n'a lieu. On repasse à 1 s pour éviter
            // la surcharge CPU ; on remet le compteur à zéro pour un redémarrage propre
            // si le layout devient disponible plus tard.
            var saved = _store.LoadIconLayout(activeId);
            if (saved.Count == 0)
            {
                _contCaptureLastKey = null;
                _contCaptureStablePolls = 0;
                _contCaptureNextProbeUtc = DateTime.UtcNow.AddMilliseconds(1000);
                return;
            }
            if (!_icons.AreLayoutMonitorsAvailable(saved)) return;

            // Mode plein : le prochain probe peut venir à 250 ms.
            _contCaptureNextProbeUtc = DateTime.UtcNow.AddMilliseconds(250);

            // Après Ctrl+Win+Flèche, Explorer peut déjà montrer le nouveau bureau
            // alors que le tick de synchronisation n'a pas encore changé activeProfileId.
            // Ne jamais capturer cette vue sous l'ancien profil pendant cette fenêtre.
            bool IsExpectedDesktop()
            {
                if (!_virtualDesktops.TryGetCurrentDesktopId(out Guid currentVd))
                    return profile.VirtualDesktopGuid is null && _lastSeenVdId is null;
                return (profile.VirtualDesktopGuid is null || profile.VirtualDesktopGuid == currentVd) &&
                    (_lastSeenVdId is null || _lastSeenVdId == currentVd);
            }
            if (!IsExpectedDesktop())
            {
                _contCaptureLastKey = null;
                _contCaptureStablePolls = 0;
                return;
            }

            var snap = _icons.SnapshotAuto();
            if (snap.Count == 0) return;

            // Auto-arrange actif : l'écran montre la grille imposée par Explorer, pas la
            // disposition de l'utilisateur. Capturer écraserait le layout mémorisé par
            // cette grille (corruption réelle du 11/12, les deux profils en x=0).
            if (_icons.IsAutoArrangeOn())
            {
                _contCaptureLastKey = null; _contCaptureStablePolls = 0;
                if (!_contCaptureAutoWarned)
                {
                    _contCaptureAutoWarned = true;
                    FileLog.Write("icons", "Capture continue suspendue : 'Réorganiser automatiquement' actif — désactivez-le (clic droit sur le bureau > Affichage) pour que les positions par profil soient mémorisées/restaurées");
                }
                return;
            }
            _contCaptureAutoWarned = false;

            if (HasDuplicateSnapshotNames(snap))
            {
                _contCaptureLastKey = null; _contCaptureStablePolls = 0;
                FileLog.Write("icons", "Capture continue suspendue : plusieurs icônes ont le même nom affiché; leur identité est ambiguë");
                return;
            }

            var expected = _store.ExpectedSnapshotNames(activeId);
            var savedNames = saved.Select(i => i.ItemName)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (snap.Any(i => !expected.Contains(i.ItemName) && !savedNames.Contains(i.ItemName)))
            {
                _contCaptureLastKey = null; _contCaptureStablePolls = 0;
                return; // écran d'un autre profil (staging en cours, autre VD…) : rien à capturer
            }
            if (!IconLayoutCapture.ContainsExpectedSavedItems(snap, saved, expected))
            {
                _contCaptureLastKey = null; _contCaptureStablePolls = 0;
                if (!_contCaptureIncompleteWarned)
                    FileLog.Write("icons", "Capture continue suspendue : icônes attendues absentes de la vue");
                _contCaptureIncompleteWarned = true;
                return;
            }
            _contCaptureIncompleteWarned = false;

            string key = LayoutKey(snap);
            if (key == _contCaptureLastKey) _contCaptureStablePolls++;
            else { _contCaptureLastKey = key; _contCaptureStablePolls = 0; }
            if (_contCaptureStablePolls < 1) return; // pas encore stable (glisser-déposer en cours…)

            if (key == LayoutKey(_store.LoadVisibleIconLayout(activeId))) return;
            if (_orchestrator.IsLayoutSettling || _orchestrator.IsLayoutCaptureBlocked ||
                ActiveProfileId() != activeId || !IsExpectedDesktop())
            {
                _contCaptureLastKey = null; _contCaptureStablePolls = 0;
                return;
            }

            _store.SaveVisibleIconLayout(activeId, snap);
            FileLog.Write("icons", $"Capture continue : positions {profile.Name} mises à jour ({snap.Count} icônes)");
        }
        catch (Exception ex)
        {
            FileLog.Write("icons", $"Capture continue ignorée : {ex.Message}");
            _contCaptureLastKey = null; _contCaptureStablePolls = 0;
        }
    }



    private void SnapshotIcons_Click(object sender, RoutedEventArgs e) => SnapshotIconsForCurrentSelection();

    /// <summary>Capture les positions affichées et les mémorise pour le profil donné. Ne jamais écraser par du vide. Retourne le nombre capturé.</summary>
    /// <param name="verifySet">true (démarrage, bascule d'icône « immédiate ») : refuse un écran
    /// montrant un autre profil (noms étrangers à l'ensemble attendu). false pour la capture
    /// MANUELLE explicite (l'utilisateur affirme que l'écran est celui du profil actif).</param>
    private int CaptureLayoutTo(DesktopProfile profile, bool verifySet = true)
    {
        try
        {
            if (_orchestrator.IsLayoutSettling)
            {
                FileLog.Write("icons", "Capture ignorée : restauration du profil en cours");
                return 0;
            }
            if (verifySet && _orchestrator.IsLayoutCaptureBlocked)
            {
                FileLog.Write("icons", "Capture automatique ignorée : restauration précédente incomplète");
                return 0;
            }
            bool IsExpectedDesktop() => profile.VirtualDesktopGuid is not Guid expected ||
                (_virtualDesktops.TryGetCurrentDesktopId(out Guid current) && current == expected);
            if (!IsExpectedDesktop())
            {
                FileLog.Write("icons", $"Capture des positions {profile.Name} ignorée : bureau virtuel non confirmé");
                return 0;
            }
            if (!_icons.AreLayoutMonitorsAvailable(_store.LoadIconLayout(profile.Id)))
            {
                FileLog.Write("icons", $"Capture des positions {profile.Name} ignorée : écran mémorisé indisponible");
                return 0;
            }
            var items = _icons.SnapshotAuto();
            if (items.Count == 0) return 0;
            if (_icons.IsAutoArrangeOn())
            {
                FileLog.Write("icons", $"Capture des positions {profile.Slug} ignorée : 'Réorganiser automatiquement' actif (positions imposées par Explorer, sans signification)");
                return 0;
            }
            if (HasDuplicateSnapshotNames(items))
            {
                FileLog.Write("icons", $"Capture des positions {profile.Slug} ignorée : noms d'icônes non uniques");
                return 0;
            }
            if (verifySet)
            {
                var expected = _store.ExpectedSnapshotNames(profile.Id);
                var saved = _store.LoadIconLayout(profile.Id);
                var savedNames = saved.Select(i => i.ItemName)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                var foreign = items.FirstOrDefault(i => !expected.Contains(i.ItemName) && !savedNames.Contains(i.ItemName));
                if (foreign is not null)
                {
                    FileLog.Write("icons", $"Capture des positions {profile.Slug} ignorée (écran étranger : {foreign.ItemName})");
                    return 0;
                }
                if (!IconLayoutCapture.ContainsExpectedSavedItems(items, saved, expected))
                {
                    FileLog.Write("icons", $"Capture des positions {profile.Name} ignorée : vue incomplète");
                    return 0;
                }
            }
            if (!IsExpectedDesktop())
            {
                FileLog.Write("icons", $"Capture des positions {profile.Name} annulée : bureau virtuel changé pendant la lecture");
                return 0;
            }
            _store.SaveVisibleIconLayout(profile.Id, items);
            if (!verifySet) _orchestrator.AllowLayoutCapture();
            FileLog.Write("icons", $"Positions {profile.Slug} mémorisées : {items.Count} icônes");
            return items.Count;
        }
        catch (Exception ex)
        {
            FileLog.Write("icons", $"Capture des positions {profile.Slug} échouée : {ex.Message}");
            return 0;
        }
    }

    private void SnapshotIconsForCurrentSelection()
    {
        if (_selected is null) { SetStatus(Loc.Get("Status_SelectProfile")); return; }
        if (_orchestrator.IsLayoutSettling) { SetStatus(Loc.Get("Status_RestoringProfile")); return; }
        if (_icons.IsAutoArrangeOn()) { SetStatus(Loc.Get("Status_DisableAutoArrange")); return; }
        try
        {
            // Ce qui est AFFICHÉ appartient au profil actif : la capture va donc au profil
            // actif en base (et non au profil simplement sélectionné dans la liste).
            var target = (ActiveProfileId() is { } aid ? _store.GetProfile(aid) : null) ?? _selected;
            if (target.DeletedAt is not null) target = _selected;
            int captured = CaptureLayoutTo(target, verifySet: false); // explicite : l'écran fait foi
            if (captured == 0) { SetStatus(Loc.Get("Status_NoIconsRead")); return; }
            string itemsNote = Loc.Format("Status_LayoutCapturedFormat", target.Name, captured);

            // Associer le bureau virtuel courant au profil dont les icônes sont AFFICHÉES
            // (target = profil actif), JAMAIS au profil simplement sélectionné dans la liste :
            // sélectionner Pro pendant que Dev est à l'écran liait Pro au bureau de Dev
            // (deux profils sur le même GUID -> la synchro appliquait ensuite le mauvais
            // profil selon le bureau navigué, icônes mélangées — bug réel).
            string note = "";
            if (_virtualDesktops.TryGetCurrentDesktopId(out Guid vdId) && target.VirtualDesktopGuid != vdId)
            {
                var owner = _store.ListProfiles()
                    .FirstOrDefault(p => p.Id != target.Id && p.VirtualDesktopGuid == vdId);
                if (owner is not null)
                {
                    FileLog.Write("icons", $"Association VD ignorée : bureau {vdId} déjà lié à « {owner.Name} » (capture pour « {target.Name} »)");
                    note = Loc.Format("Status_VdAlreadyLinkedToOtherFormat", owner.Name);
                }
                else
                {
                    target.VirtualDesktopGuid = vdId;
                    _store.UpsertProfile(target);
                    SyncSelectedVdGuid(target);
                    note = Loc.Format("Status_VdAssociatedFormat", target.Name, vdId);
                }
            }
            SetStatus(itemsNote + note);
        }
        catch (Exception ex)
        {
            SetStatus(Loc.Format("Status_IconsCaptureFailedFormat", ex.Message));
        }
    }

    private void RestoreIcons_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is null) { SetStatus(Loc.Get("Status_SelectProfile")); return; }
        if (_orchestrator.IsLayoutSettling) { SetStatus(Loc.Get("Status_RestoringProfile")); return; }
        if (ActiveProfileId() != _selected.Id) { SetStatus(Loc.Get("Status_SwitchToProfileFirst")); return; }
        var layout = _store.LoadVisibleIconLayout(_selected.Id);
        if (layout.Count == 0) { SetStatus(Loc.Get("Status_NoLayoutCaptured")); return; }
        Guid? desktop = _virtualDesktops.TryGetCurrentDesktopId(out Guid current) ? current : null;
        int placed = _icons.Restore(layout, () => _orchestrator.IsLayoutSettling ||
            (desktop is Guid expected && (!_virtualDesktops.TryGetCurrentDesktopId(out Guid now) || now != expected)));
        if (placed == layout.Count) _orchestrator.AllowLayoutCapture();
        else _orchestrator.BlockLayoutCapture();
        SetStatus(Loc.Format("Status_IconsRestoredFormat", placed, layout.Count));
    }

    // ---------- Synchro bureau virtuel Windows courant ----------

    private void VirtualDesktopSync_Tick(object? sender, EventArgs e) => CheckVirtualDesktopSync(force: false);

    /// <summary>
    /// Applique le profil correspondant au bureau virtuel Windows courant.
    /// Correspondance 1 : lien GUID explicite (créé à la sauvegarde du profil).
    /// Correspondance 2 (fallback par position, activé par défaut) :
    /// bureau N → profil N (ordre de la liste) quand le bureau n'a pas de lien GUID
    /// et que le profil à cette position n'en a pas non plus. C'est ce qui rend
    /// Ctrl+Win+Flèches → profil effectif même pour un profil jamais lié à la main
    /// (cas réel observé : profil « Dev » sans GUID). Déclenchement uniquement sur
    /// CHANGEMENT de bureau (sauf force explicite : bouton/raccourci « resynchroniser »).
    /// Retourne true si un switch a été appliqué.
    /// </summary>
    private bool CheckVirtualDesktopSync(bool force)
    {
        try
        {
            if (!_virtualDesktops.TryGetCurrentDesktopId(out Guid current)) return false;
            if (!force && _lastSeenVdId == current) return false;
            _lastSeenVdId = current;

            var profiles = _store.ListProfiles();
            var profile = profiles.FirstOrDefault(p => p.VirtualDesktopGuid == current);
            string mode = Loc.Get("VdSync_ModeGuidLink");
            if (profile is null && PositionalSyncEnabled())
            {
                var ids = _virtualDesktops.EnumerateDesktopIds();
                int index = ids.ToList().IndexOf(current);
                if (index >= 0 && index < profiles.Count && profiles[index].VirtualDesktopGuid is null)
                {
                    profile = profiles[index];
                    mode = Loc.Get("VdSync_ModePosition");
                }
            }
            if (profile is null)
            {
                // Aucun profil lié à ce bureau virtuel : restaurer le fond d'origine
                // et réinitialiser la taskbar aux réglages globaux, sinon un profil
                // (ex. "dev") resterait appliqué sur les autres bureaux virtuels.
                var original = _store.GetMeta("wallpaper.beforeFirstSwitch");
                if (!string.IsNullOrWhiteSpace(original) && File.Exists(original))
                {
                    var currentWallpaper = WallpaperService.TryGetCurrent("");
                    if (!string.Equals(currentWallpaper, original, StringComparison.OrdinalIgnoreCase))
                    {
                        try { WallpaperService.SetForAllMonitors(original); }
                        catch (Exception ex) { FileLog.Write("vdsync", $"Restauration fond d'origine échouée : {ex.Message}"); }
                    }
                }
                // Réinitialiser la taskbar aux réglages globaux (pas de profil lié).
                SyncTaskbarProfile(null);
                _store.SetMeta("activeProfileId", null);
                return false;
            }
            string? previousActiveId = ActiveProfileId();
            if (previousActiveId == profile.Id) return false;

            FileLog.Write("vdsync", $"Changement de bureau virtuel Windows -> profil {profile.Name} ({mode})");
            bool ok = _orchestrator.SwitchTo(profile, captureLayout: false);
            if (ok)
            {
                if (_selected is not null && _selected.Id == previousActiveId &&
                    (!_isProfileOpen || ProfileOverlay.ProfileName.Trim() == _selected.Name))
                    SelectProfileBySlug(profile.Slug);
                else
                    LoadIconCatalog();
                // Appliquer la taskbar du profil devenu actif sur ce bureau virtuel.
                SyncTaskbarProfile(profile.Slug);
                SetStatus(Loc.Format("Status_ProfileSyncedFormat", profile.Name, mode));
            }
            else
            {
                // Switch perdu (verrou déjà pris par un switch encore en cours lors d'une
                // bascule RAPIDE) : ne pas marquer ce bureau comme « vu » — le tick suivant
                // (500 ms) réessaiera, au lieu de rester durablement sur le mauvais profil
                // jusqu'au prochain changement de bureau.
                _lastSeenVdId = null;
                FileLog.Write("vdsync", $"Switch vers {profile.Name} différé (verrou occupé), nouvel essai au tick suivant");
            }
            return ok;
        }
        catch (Exception ex)
        {
            FileLog.Write("vdsync", $"Synchro VD en échec : {ex.Message}");
            return false;
        }
    }

    /// <summary>Fallback par position actif sauf désactivation explicite en base (META « vdSync.positionalFallback » = « 0 »).</summary>
    private bool PositionalSyncEnabled() => _store.GetMeta("vdSync.positionalFallback") != "0";

    /// <summary>
    /// Résout un nom d'icône (snapshot Explorer ou layout sauvegardé) vers l'item
    /// du catalogue. Gère les noms avec/sans extension et les noms tronqués
    /// (« nouveau 1… ») en préfixe unique.
    /// </summary>
    private DesktopCatalogItem? FindCatalogItem(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;

        var items = _store.ListCatalogItems();
        foreach (var item in items)
        {
            if (string.Equals(item.FileName, name, StringComparison.OrdinalIgnoreCase))
                return item;
            if (string.Equals(Path.GetFileNameWithoutExtension(item.FileName), name, StringComparison.OrdinalIgnoreCase))
                return item;
        }

        // Le layout sauvegardé peut contenir des noms tronqués (« nouveau 1… ») :
        // on tolère un préfixe unique pour rester fidèle au libellé réel.
        var trimmed = name.TrimEnd('…', '.');
        if (trimmed.Length >= 4)
        {
            var matches = items
                .Where(i =>
                {
                    string display = Path.GetFileNameWithoutExtension(i.FileName);
                    return display.StartsWith(trimmed, StringComparison.OrdinalIgnoreCase)
                        || i.FileName.StartsWith(trimmed, StringComparison.OrdinalIgnoreCase);
                })
                .ToList();
            if (matches.Count == 1) return matches[0];
        }
        return null;
    }

    private bool IsIconVisible(DesktopCatalogItem item, string profileId)
    {
        if (item.Kind == DesktopItemKind.Public) return true;
        var visibility = _store.GetIconVisibilityMap(profileId);
        return !visibility.TryGetValue(item.ItemKey, out bool shown) || shown;
    }

    private ImageSource? ExtractCatalogIcon(DesktopCatalogItem item, string profileSlug)
    {
        string? iconPath = ResolveItemPath(item, new List<string?>
        {
            _folders.GetCurrentDesktopFolder(),
            _iconVisibility.StashDirForSlug(profileSlug),
            _store.GetMeta("desktopFolder.beforeFirstSwitch"),
        });
        return iconPath is not null ? ExtractIconImage(iconPath) : null;
    }

    /// <summary>Calcule les zones réservées théoriques de la barre des tâches pour un ensemble de réglages donnés,
    /// à partir des moniteurs détectés. Utilisée pour l'anti-collision dans l'aperçu quand le panel d'édition est ouvert.</summary>
    private IReadOnlyList<(PixelRect Moniteur, PixelRect Réservé)> CalculerZonesRéservéesThéoriques(TaskbarSettings settings)
    {
        // Marge supplémentaire entre la barre et les icônes, pour éviter qu'elles ne se touchent.
        const int MarginPx = 12;

        var monitorRects = _taskbarHost.GetMonitorRects();
        var reserved = new List<(PixelRect Moniteur, PixelRect Réservé)>(monitorRects.Count);
        int thicknessPx = Math.Max(1, (int)Math.Round(settings.EffectiveHeightDip));
        foreach (var m in monitorRects)
        {
            var bar = TaskbarGeometry.ComputeBarRect(m, settings.Position, thicknessPx, settings.LengthPercent);
            // Inflater la zone réservée vers l'extérieur de l'écran afin d'écarter les icônes de la barre.
            PixelRect marge = settings.Position switch
            {
                TaskbarPosition.Bottom => bar with { Bottom = bar.Bottom + MarginPx },
                TaskbarPosition.Top => bar with { Top = bar.Top - MarginPx },
                TaskbarPosition.Left => bar with { Left = bar.Left - MarginPx },
                TaskbarPosition.Right => bar with { Right = bar.Right + MarginPx },
                _ => bar,
            };
            reserved.Add((m, marge));
        }
        return reserved;
    }

    private List<PreviewIconEntry> BuildLivePreviewIcons(IReadOnlyList<IconLayoutItem> live,
        IReadOnlyList<(PixelRect Moniteur, PixelRect Réservé)>? reservedByMonitorOverride = null)
    {
        var result = new List<PreviewIconEntry>();
        var profile = _selected;
        if (profile is null) return result;

        // L'aperçu représente l'écran principal : les icônes des autres
        // moniteurs n'ont pas de place dans ce canevas.
        string? primaryDevice = IconLayoutService.GetPrimaryMonitorDevice();
        if (primaryDevice is null) return result;
        string primaryMonitorId = IconLayoutCoordinates.MonitorPrefix + primaryDevice;

        // Zones réservées : zones théoriques du panel (clone) si fourni, sinon zones réelles du bureau.
        var reservedByMonitor = reservedByMonitorOverride ?? _taskbarHost.GetAllReservedRects();

        // Source de vérité : positions SQLite du profil (déjà corrigées par
        // AssurerPositionIcône et AppliquerRésolutionCollision). On ne fait pas
        // confiance à SnapshotAuto() (live) pour les nouvelles icônes, car Explorer
        // peut les placer à (0,0) ou en collision avant que MoveIconLive ne les déplace.
        var layoutSqlite = _store.LoadIconLayout(profile.Id);

        var itemsPourAperçu = new List<IconLayoutItem>();
        var nomsSqlite = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in layoutSqlite)
        {
            if (!string.Equals(item.MonitorId, primaryMonitorId, StringComparison.OrdinalIgnoreCase))
                continue;
            var catalog = FindCatalogItem(item.ItemName);
            if (catalog is not null && !IsIconVisible(catalog, profile.Id))
                continue;
            itemsPourAperçu.Add(item);
            nomsSqlite.Add(item.ItemName);
        }

        // Compléter avec SnapshotAuto() pour les icônes visibles qui n'ont pas encore
        // de position dans SQLite (cas rare, juste après activation).
        foreach (var item in live)
        {
            if (nomsSqlite.Contains(item.ItemName)) continue;
            if (!string.Equals(item.MonitorId, primaryMonitorId, StringComparison.OrdinalIgnoreCase))
                continue;
            var catalog = FindCatalogItem(item.ItemName);
            if (catalog is not null && !IsIconVisible(catalog, profile.Id))
                continue;
            itemsPourAperçu.Add(item);
        }

        if (itemsPourAperçu.Count == 0) return result;

        // Anti-collision : icône ↔ taskbar (priorité à la barre) et icône ↔ icône.
        // Délègue le calcul pure logique à GestionnaireCollisionIcônesBarre.
        var espacement = _taskbarSettings?.IconSpacingDip ?? 8.0;
        var déplacements = _gestionnaireCollision.CalculerDéplacements(itemsPourAperçu, reservedByMonitor, espacement);

        // Appliquer les déplacements calculés aux positions.
        foreach (var (nomIcône, nouvelleX, nouvelleY) in déplacements)
        {
            var item = itemsPourAperçu.FirstOrDefault(i => string.Equals(i.ItemName, nomIcône, StringComparison.OrdinalIgnoreCase));
            if (item is not null)
            {
                int index = itemsPourAperçu.IndexOf(item);
                itemsPourAperçu[index] = item with { PosX = nouvelleX, PosY = nouvelleY };
            }
        }

        foreach (var item in itemsPourAperçu)
        {
            // Positions en pixels physiques au DPI de l'écran -> DIP de l'aperçu (96).
            double scale = 96.0 / Math.Max(1, item.Dpi);
            double x = item.PosX * scale;
            double y = item.PosY * scale;

            ImageSource? icon = FindCatalogItem(item.ItemName) is { } catalog
                ? ExtractCatalogIcon(catalog, profile.Slug)
                : null;

            result.Add(new PreviewIconEntry(item.ItemName, icon, x, y, ExactPosition: true, SourceName: item.ItemName));
        }
        return result;
    }

    private List<PreviewIconEntry> BuildSavedPreviewIcons(string profileId,
        IReadOnlyList<(PixelRect Moniteur, PixelRect Réservé)>? reservedByMonitorOverride = null)
    {
        var result = new List<PreviewIconEntry>();

        // Zones réservées : zones théoriques du panel (clone) si fourni, sinon zones réelles du bureau.
        var reservedByMonitor = reservedByMonitorOverride ?? _taskbarHost.GetAllReservedRects();

        // Source de vérité : positions SQLite du profil (déjà corrigées par
        // AssurerPositionIcône et AppliquerRésolutionCollision).
        var layoutSqlite = _store.LoadIconLayout(profileId);

        var itemsPourAperçu = new List<IconLayoutItem>();
        var represented = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in layoutSqlite)
        {
            if (string.IsNullOrWhiteSpace(item.ItemName)) continue;

            var catalog = FindCatalogItem(item.ItemName);
            if (catalog is not null)
            {
                if (!IsIconVisible(catalog, profileId)) continue;
                represented.Add(catalog.ItemKey);
            }

            itemsPourAperçu.Add(item);
        }

        // Icônes visibles absentes du layout enregistré : on les ajoute en flux,
        // avec une position libre trouvée par le gestionnaire de collision
        // (hors taskbar et hors collision avec les autres icônes).
        int tailleCellule = 48 + (int)Math.Max(0.0, _taskbarSettings?.IconSpacingDip ?? 8.0);
        int fluxX = 100;
        int fluxY = 100;
        foreach (var item in _store.ListCatalogItems())
        {
            if (!IsIconVisible(item, profileId)) continue;
            if (represented.Contains(item.ItemKey)) continue;

            var positionLibre = _gestionnaireCollision.TrouverPositionLibre(
                fluxX, fluxY, tailleCellule, itemsPourAperçu, reservedByMonitor);

            itemsPourAperçu.Add(new IconLayoutItem(
                item.ItemKey, "monitor:primary", 96, positionLibre.X, positionLibre.Y));
            represented.Add(item.ItemKey);

            fluxX = positionLibre.X + 80;
            fluxY = positionLibre.Y;
            if (fluxX > 1200) { fluxX = 100; fluxY += 80; }
        }

        if (itemsPourAperçu.Count == 0) return result;

        // Anti-collision : icône ↔ taskbar (priorité à la barre) et icône ↔ icône.
        var espacement = _taskbarSettings?.IconSpacingDip ?? 8.0;
        var déplacements = _gestionnaireCollision.CalculerDéplacements(itemsPourAperçu, reservedByMonitor, espacement);

        foreach (var (nomIcône, nouvelleX, nouvelleY) in déplacements)
        {
            var item = itemsPourAperçu.FirstOrDefault(i => string.Equals(i.ItemName, nomIcône, StringComparison.OrdinalIgnoreCase));
            if (item is not null)
            {
                int index = itemsPourAperçu.IndexOf(item);
                itemsPourAperçu[index] = item with { PosX = nouvelleX, PosY = nouvelleY };
            }
        }

        foreach (var item in itemsPourAperçu)
        {
            double scale = 96.0 / Math.Max(1, item.Dpi);
            double x = item.PosX * scale;
            double y = item.PosY * scale;

            var catalog = FindCatalogItem(item.ItemName);
            string name = catalog is not null
                ? Path.GetFileNameWithoutExtension(catalog.FileName)
                : item.ItemName;
            ImageSource? icon = catalog is null ? null : ExtractCatalogIcon(catalog, _selected?.Slug ?? "");

            result.Add(new PreviewIconEntry(name, icon, x, y));
        }

        return result;
    }

    /// <summary>
    /// Résout les collisions entre les icônes du bureau et la barre des tâches pour le profil donné.
    /// Déplace les icônes qui se trouveraient sous la barre, avec priorité absolue à la barre.
    /// Délègue le calcul pure logique à <see cref="GestionnaireCollisionIcônesBarre"/>.
    /// </summary>
    internal void AppliquerRésolutionCollision(string? profileId)
    {
        if (profileId is null) return;
        var layout = _store.LoadIconLayout(profileId);
        var zonesRéservées = _taskbarHost.GetAllReservedRects();
        var espacement = _taskbarSettings?.IconSpacingDip ?? 8.0;
        var déplacements = _gestionnaireCollision.CalculerDéplacements(layout, zonesRéservées, espacement);
        if (déplacements.Count == 0) return;

        bool changed = false;
        foreach (var (nomIcône, nouvelleX, nouvelleY) in déplacements)
        {
            var item = layout.FirstOrDefault(i => string.Equals(i.ItemName, nomIcône, StringComparison.OrdinalIgnoreCase));
            if (item is null) continue;
            double dipScale = 96.0 / Math.Max(1, item.Dpi);
            _store.SaveIconLayoutItem(profileId, new IconLayoutItem(item.ItemName, item.MonitorId, item.Dpi, nouvelleX, nouvelleY));

            // Déplacer avec retry : une icône nouvellement visible n'est pas toujours
            // encore dans SysListView32 d'Explorer au premier appel.
            bool moved = DeplacerIconeAvecRetry(item.ItemName, nouvelleX * dipScale, nouvelleY * dipScale);
            FileLog.Write("taskbar", $"Icône '{item.ItemName}' déplacée ({item.PosX},{item.PosY}) → ({nouvelleX},{nouvelleY}) pour taskbar : {(moved ? "OK" : "échec MoveIconLive")}");
            changed = true;
        }

        if (changed)
        {
            FileLog.Write("taskbar", $"Icônes décalées pour la taskbar (profil {profileId})");
            Dispatcher.BeginInvoke(new Action(RefreshDesktopPreview), DispatcherPriority.Background);
        }
    }

    /// <summary>
    /// Déplace une icône sur le bureau virtuel avec retry. Si l'icône n'est pas
    /// encore apparue dans l'aperçu d'Explorer (SysListView32) au premier appel,
    /// on retente après un délai croissant (jusqu'à 3 tentatives).
    /// </summary>
    private bool DeplacerIconeAvecRetry(string itemName, double x, double y)
    {
        const int maxTentatives = 3;
        const int délaiInitialMs = 300;

        for (int tentative = 1; tentative <= maxTentatives; tentative++)
        {
            bool moved = _icons.MoveIconLive(itemName, x, y);
            if (moved) return true;

            if (tentative < maxTentatives)
            {
                System.Threading.Thread.Sleep(délaiInitialMs * tentative);
            }
        }
        return false;
    }

    /// <summary>Bascule la visibilité d'une icône en direct sur le bureau virtuel réel.
    /// Seule le profil actif est affecté (les profils inactifs sont ignorés).</summary>
    public void SetIconVisibilityLive(string itemKey, bool visible)
    {
        string? idActif = _serviceVisibilité.BasculerVisibilitéIcône(itemKey, visible);
        if (idActif is null) return;

        if (visible)
        {
            // Une icône rendue visible peut ne pas avoir de position enregistrée
            // dans le layout (nouvelle icône, ou icône ressortie du stash).
            // Lui attribuer une position par défaut avant l'anti-collision,
            // sinon elle apparaît à (0,0) — sous la taskbar ou sur une autre icône.
            AssurerPositionIcône(idActif, itemKey);

            // Anti-collision : icône ↔ taskbar (priorité à la barre) et icône ↔ icône.
            AppliquerRésolutionCollision(idActif);
        }

        // Rafraîchir l'aperçu en direct.
        RefreshDesktopPreview();
    }

    /// <summary>
    /// S'assure qu'une icône possède une position dans le layout du profil.
    /// Si aucune position n'est enregistrée, lui en attribue une par défaut
    /// garantie hors de la zone réservée de la taskbar et hors collision
    /// avec les autres icônes.
    /// </summary>
    private void AssurerPositionIcône(string profileId, string itemKey)
    {
        var layout = _store.LoadIconLayout(profileId);
        bool déjàPositionné = layout.Any(i => string.Equals(i.ItemName, itemKey, StringComparison.OrdinalIgnoreCase));
        if (déjàPositionné) return;

        var zonesRéservées = _taskbarHost.GetAllReservedRects();
        var espacement = _taskbarSettings?.IconSpacingDip ?? 8.0;
        int tailleCellule = 48 + (int)Math.Max(0.0, espacement);

        // Position de départ : après la dernière icône placée, ou (100,100) par défaut.
        int baseX = 100;
        int baseY = 100;
        var dernières = layout.OrderByDescending(i => i.PosY).ThenByDescending(i => i.PosX).Take(5).ToList();
        if (dernières.Count > 0)
        {
            baseX = Math.Max(baseX, dernières.Max(i => i.PosX) + 80);
            baseY = Math.Max(baseY, dernières.Max(i => i.PosY) + 80);
        }

        // Chercher une cellule libre en spirale, hors zone réservée de la taskbar et hors
        // collision avec toutes les autres icônes déjà placées. Garantit que l'icône
        // activée ne se retrouve ni sous la barre, ni sur une autre icône.
        var positionLibre = _gestionnaireCollision.TrouverPositionLibre(baseX, baseY, tailleCellule, layout, zonesRéservées);

        _store.SaveIconLayoutItem(profileId, new IconLayoutItem(itemKey, "monitor:primary", 96, positionLibre.X, positionLibre.Y));
        FileLog.Write("icons", $"Position par défaut attribuée à '{itemKey}' : ({positionLibre.X},{positionLibre.Y})");
    }

    internal void RefreshDesktopPreview()
    {
        if (DesktopPreview is null) return;

        PreviewProfileTitle.Text = _selected is not null
            ? $"Aperçu — {_selected.Name}"
            : "Aperçu du bureau";

        List<PreviewIconEntry> visibleIcons;
        if (_selected is null)
        {
            visibleIcons = new List<PreviewIconEntry>();
        }
        else if (string.Equals(ActiveProfileId(), _selected.Id, StringComparison.Ordinal))
        {
            // Le bureau affiché est celui du profil actif : on lit les positions
            // réelles (ordre + coordonnées) plutôt que le layout sauvegardé,
            // qui peut être obsolète ou partiellement corrompu.
            var reservedTheorique = _isDesktopSettingsOpen && DesktopSettingsOverlay.PendingTaskbarSettings is { } pendingTs
                ? CalculerZonesRéservéesThéoriques(pendingTs)
                : null;
            visibleIcons = BuildLivePreviewIcons(_icons.SnapshotAuto(), reservedTheorique);
        }
        else
        {
            var reservedTheorique = _isDesktopSettingsOpen && DesktopSettingsOverlay.PendingTaskbarSettings is { } pendingTs
                ? CalculerZonesRéservéesThéoriques(pendingTs)
                : null;
            visibleIcons = BuildSavedPreviewIcons(_selected.Id, reservedTheorique);
        }

        // Quand le panneau Icons est ouvert, appliquer la visibilité en attente
        // (modifiée dans le panel, pas encore appliquée) à l'aperçu :
        // - retire les icônes masquées en attente
        // - ajoute les icônes nouvellement visibles avec anti-collision
        var panelVisibility = DesktopSettingsOverlay.PendingIconVisibility;
        if (panelVisibility is not null)
        {
            visibleIcons = visibleIcons
                .Where(i => !panelVisibility.TryGetValue(i.Name, out var v) || v)
                .ToList();

            var nouvelles = panelVisibility
                .Where(kvp => kvp.Value && !visibleIcons.Any(i => string.Equals(i.Name, kvp.Key, StringComparison.OrdinalIgnoreCase)))
                .ToList();

            if (nouvelles.Any())
            {
                var reservedByMonitor = _taskbarHost.GetAllReservedRects();
                var previewTaskbarSettings = _isDesktopSettingsOpen && DesktopSettingsOverlay.PendingTaskbarSettings is { } pendingTs
                    ? pendingTs
                    : _taskbarSettings;
                var espacement = previewTaskbarSettings?.IconSpacingDip ?? 8.0;
                int tailleCellule = 48 + (int)Math.Max(0.0, espacement);

                // Items existants avec positions (DIP -> pixels physiques approx. Dpi=96)
                var itemsExistants = new List<IconLayoutItem>();
                foreach (var ic in visibleIcons.Where(i => i.X.HasValue && i.Y.HasValue))
                {
                    itemsExistants.Add(new IconLayoutItem(
                        ic.Name, "monitor:primary", 96, (int)Math.Round(ic.X.Value), (int)Math.Round(ic.Y.Value)));
                }

                int fluxX = 100;
                int fluxY = 100;
                foreach (var kvp in nouvelles)
                {
                    var catalog = FindCatalogItem(kvp.Key);
                    if (catalog is null) continue;

                    var positionLibre = _gestionnaireCollision.TrouverPositionLibre(
                        fluxX, fluxY, tailleCellule, itemsExistants, reservedByMonitor);

                    ImageSource? icon = ExtractCatalogIcon(catalog, _selected!.Slug);
                    visibleIcons.Add(new PreviewIconEntry(
                        kvp.Key, icon, positionLibre.X, positionLibre.Y, ExactPosition: true, SourceName: kvp.Key));

                    itemsExistants.Add(new IconLayoutItem(
                        kvp.Key, "monitor:primary", 96, positionLibre.X, positionLibre.Y));

                    fluxX = positionLibre.X + 80;
                    fluxY = positionLibre.Y;
                }
            }

            RenderPreviewIcons(visibleIcons);
            UpdateApplyPreviewButtonVisibility();
        }
        else
        {
            RenderPreviewIcons(visibleIcons);
            UpdateApplyPreviewButtonVisibility();
        }
    }

    /// <summary>
    /// Hydrate les icônes de débordement de la barre de notification (pop-up natif
    /// ouvert) pour le mode « toutes les icônes », puis rafraîchit l'aperçu.
    /// Appelé par le panneau d'édition quand l'utilisateur passe en
    /// « afficher toutes les icônes ».
    /// </summary>
    public async Task HydrateHiddenIconsForSettingsAsync(TaskbarSettings settings)
    {
        try
        {
            var window = _taskbarHost.PrimaryWindow;
            if (window is null) return;

        }
        catch (Exception ex)
        {
            FileLog.Write("taskbar", $"Hydration icônes cachées (aperçu) échouée : {ex.Message}");
        }
        finally
        {
            RefreshDesktopPreview();
        }
    }

    private bool IsPreviewShowingActiveProfile() =>
        _selected is not null &&
        string.Equals(ActiveProfileId(), _selected.Id, StringComparison.Ordinal);

    private void RenderPreviewIcons(IReadOnlyList<PreviewIconEntry> visibleIcons)
    {
        if (DesktopPreview is null) return;
        bool active = IsPreviewShowingActiveProfile();

        // Quand le panneau d'édition est ouvert, utiliser ses réglages en attente
        // (clone) pour l'aperçu : l'utilisateur voit immédiatement ses modifs
        // de position/forme/etc. sans qu'elles soient appliquées au bureau réel.
        var settings = _isDesktopSettingsOpen && DesktopSettingsOverlay.PendingTaskbarSettings is { } pending
            ? pending
            : _taskbarSettings;

        DesktopPreview.Render(_selected?.WallpaperPath, visibleIcons, settings, ExtractIconImage,
            () => _taskbarHost.PrimaryWindow?.GetFullTrayPreviewIcons() ?? Array.Empty<CustomTaskbarWindow.TrayPreviewIcon>(),
            allowIconDrag: active,
            allowTaskbarDrag: active);
    }

    private static void ReorderPinnedApps(TaskbarSettings settings, IReadOnlyList<string> tokens)
    {
        var pinsByToken = new Dictionary<string, PinnedTaskbarApp>(StringComparer.OrdinalIgnoreCase);
        foreach (var pin in settings.PinnedApps)
            pinsByToken[CustomTaskbarWindow.PinToken(pin)] = pin;

        var ordered = new List<PinnedTaskbarApp>();
        foreach (string token in tokens)
        {
            if (pinsByToken.TryGetValue(token, out var pin) && !ordered.Contains(pin))
                ordered.Add(pin);
        }
        foreach (var pin in settings.PinnedApps)
        {
            if (!ordered.Contains(pin)) ordered.Add(pin);
        }
        settings.PinnedApps = ordered;
    }

    private void ApplyPreviewTaskbarOrder(IReadOnlyList<string> order)
    {
        var settings = _activeTaskbarSettings;
        settings.IconOrder = order.ToList();
        ReorderPinnedApps(settings, order);

        try { TaskbarSettingsStore.Save(settings); }
        catch (Exception ex) { FileLog.Write("taskbar", $"Ordre de barre d'apercu non persisté : {ex.Message}"); }

        _taskbarSettings = settings;
        _taskbarHost.Apply(settings);
        RefreshDesktopPreview();
    }

    private void ApplyPreviewTaskbarPlacement(string token, double along, double y)
    {
        if (string.IsNullOrWhiteSpace(token)) return;
        var settings = _activeTaskbarSettings;
        settings.IconPlacements ??= new List<IconPlacement>();
        var placement = settings.IconPlacements.FirstOrDefault(p =>
            string.Equals(p.Token, token, StringComparison.OrdinalIgnoreCase));
        if (placement is null)
        {
            placement = new IconPlacement { Token = token };
            settings.IconPlacements.Add(placement);
        }
        placement.X = Math.Clamp(along, 0, 10000);
        placement.Y = 0;

        try { TaskbarSettingsStore.Save(settings); }
        catch (Exception ex) { FileLog.Write("taskbar", $"Placement de barre d'apercu non persisté : {ex.Message}"); }

        _taskbarSettings = settings;
        _taskbarHost.Apply(settings);
        RefreshDesktopPreview();
    }

    // --- Panneau latéral d'édition du bureau (remplace les anciennes modales Window) ---

    private void OpenDesktopSettingsPanel(DesktopSettingsPanel.ViewMode mode)
    {
        if (_selected is null) return;

        if (_isSettingsOpen) CloseSettingsPanel();
        if (_isStateOpen) CloseStatePanel();
        if (_isProfileOpen) CloseProfilePanel();

        DesktopSettingsOverlay.Configure(
            this,
            _store,
            _selected,
            _iconVisibility,
            _folders,
            ExtractIconImage,
            _taskbarSettings,
            settings =>
            {
                var oldPosition = _taskbarSettings.Position;
                // settings est le clone du panneau : recopier ses valeurs dans les
                // réglages actifs (objet distinct) afin que le timer de synchro VD
                // (_taskbarHost.Apply(_activeTaskbarSettings)) n'applique pas l'état
                // intermédiaire du panneau en dehors du clic sur « Appliquer ».
                _activeTaskbarSettings.CopyFrom(settings);
                _taskbarSettings = _activeTaskbarSettings;
                _taskbarHost.Apply(_activeTaskbarSettings);
                // Le panneau doit afficher la position réellement appliquée
                // (il peut avoir été reconfiguré avec un objet différent).
                DesktopSettingsOverlay.SyncTaskbarSettings(_activeTaskbarSettings);

                // Rafraîchir l'aperçu de façon différée sur le thread UI : la sélection
                // qui a déclenché cet événement est encore en cours de traitement. Appeler
                // RefreshDesktopPreview() de manière synchrone relancerait ActiveProfileId()
                // → GetMeta() (lecture SQLite) en plein milieu de l'événement UI, ce qui
                // lève une NullReferenceException fatale sur la connexion déjà sollicitée.
                Dispatcher.BeginInvoke(new Action(() => RefreshDesktopPreview()), DispatcherPriority.Background);

                // Si la position de la taskbar a changé (ex. Bas → Gauche), décaler
                // les icônes du bureau qui se trouveraient dans la nouvelle zone réservée.
                if (oldPosition != settings.Position)
                {
                    string? offsetProfileId = ActiveProfileId() ?? _selected?.Id;
                    if (offsetProfileId is not null)
                        AppliquerRésolutionCollision(offsetProfileId);
                }
            },
            _notificationSettings,
            settings =>
            {
                _notificationSettings = settings;
                Dispatcher.BeginInvoke(new Action(() => RefreshDesktopPreview()), DispatcherPriority.Background);
            });

        DesktopSettingsOverlay.SetView(mode);

        if (!_isDesktopSettingsOpen)
        {
            _isDesktopSettingsOpen = true;
            OpenDesktopSettingsPanelLayout();
        }
        else
        {
            DesktopSettingsOverlay.SetView(mode);
        }
    }

    private void CloseDesktopSettingsPanel()
    {
        if (!_isDesktopSettingsOpen) return;
        // Fermeture : persistance uniquement. Les modifications restent dans l'aperçu
        // et ne sont propagées à la barre des tâches custom que via le bouton « Appliquer »
        // situé sous l'aperçu.
        DesktopSettingsOverlay.SaveAllSettings();
        _isDesktopSettingsOpen = false;
        CloseDesktopSettingsPanelLayout();
        UpdateApplyPreviewButtonVisibility();
    }

    private void ApplyPreviewButton_Click(object sender, RoutedEventArgs e)
    {
        DesktopSettingsOverlay.ApplyPendingChanges();
        UpdateApplyPreviewButtonVisibility();
    }

    internal void UpdateApplyPreviewButtonVisibility()
    {
        bool show = _isDesktopSettingsOpen && DesktopSettingsOverlay.HasPendingChanges;
        ApplyPreviewButton.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Ouvre le panneau latéral droit : aperçu 2/3, panneau 1/3, coulissement depuis la droite.</summary>
    private void OpenDesktopSettingsPanelLayout()
    {
        double width = MainContentHost.ActualWidth > 0
            ? MainContentHost.ActualWidth
            : Math.Max(400, ActualWidth - 280);

        DesktopSettingsContainer.Visibility = Visibility.Visible;

        // Répartition 2/3 aperçu, 1/3 panneau (la colonne du panneau pousse l'aperçu)
        PreviewColumn.Width = new GridLength(2, GridUnitType.Star);
        DesktopSettingsColumn.Width = new GridLength(1, GridUnitType.Star);

        DesktopSettingsSlideTransform.X = width;
        var animation = new System.Windows.Media.Animation.DoubleAnimation
        {
            From = width,
            To = 0,
            Duration = TimeSpan.FromMilliseconds(280),
            EasingFunction = new System.Windows.Media.Animation.CubicEase
            {
                EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut
            }
        };
        DesktopSettingsSlideTransform.BeginAnimation(
            System.Windows.Media.TranslateTransform.XProperty, animation);
    }

    private void CloseDesktopSettingsPanelLayout()
    {
        double width = MainContentHost.ActualWidth > 0
            ? MainContentHost.ActualWidth
            : Math.Max(400, ActualWidth - 280);

        var animation = new System.Windows.Media.Animation.DoubleAnimation
        {
            From = DesktopSettingsSlideTransform.X,
            To = width,
            Duration = TimeSpan.FromMilliseconds(220),
            EasingFunction = new System.Windows.Media.Animation.CubicEase
            {
                EasingMode = System.Windows.Media.Animation.EasingMode.EaseIn
            }
        };
        animation.Completed += (_, _) =>
        {
            DesktopSettingsContainer.Visibility = Visibility.Collapsed;
            DesktopSettingsSlideTransform.BeginAnimation(
                System.Windows.Media.TranslateTransform.XProperty, null);
            DesktopSettingsSlideTransform.X = 0;

            // Réduction : aperçu reprend tout l'espace, panneau masqué
            PreviewColumn.Width = new GridLength(1, GridUnitType.Star);
            DesktopSettingsColumn.Width = new GridLength(0);
        };
        DesktopSettingsSlideTransform.BeginAnimation(
            System.Windows.Media.TranslateTransform.XProperty, animation);
    }

    // --- Anciennes modales conservées comme compatibilité si besoin ---

    private void OpenWallpaperSettingsDialog()
    {
        OpenDesktopSettingsPanel(DesktopSettingsPanel.ViewMode.Wallpaper);
    }

    private void OpenIconsSettingsDialog()
    {
        OpenDesktopSettingsPanel(DesktopSettingsPanel.ViewMode.Icons);
    }

    private void OpenTaskbarSettingsDialog()
    {
        OpenDesktopSettingsPanel(DesktopSettingsPanel.ViewMode.Taskbar);
    }

    private void OpenNotificationsSettingsDialog()
    {
        OpenDesktopSettingsPanel(DesktopSettingsPanel.ViewMode.Notifications);
    }

    // ---------- Barre des tâches custom (phase 2) ----------

    /// <summary>Slug du profil ACTIF (meta activeProfileId), ou null si aucun profil actif.</summary>
    private string? ActiveProfileSlug()
    {
        string? id = ActiveProfileId();
        if (id is null) return null;
        return _store.GetProfile(id)?.Slug;
    }

    /// <summary>
    /// Charge les réglages de barre d'un profil (settings-{slug}.json). À la
    /// première activation (fichier absent), on clone les réglages GLOBAUX
    /// comme point de départ : le profil hérite de la barre courante puis
    /// diverge ensuite librement — même logique que le fond d'écran par profil.
    /// </summary>
    private TaskbarSettings LoadTaskbarSettingsForProfile(string? slug)
    {
        if (string.IsNullOrWhiteSpace(slug))
        {
            var global = TaskbarSettingsStore.Load();
            global.ProfileSlug = null;
            return global;
        }

        string path = TaskbarSettingsStore.GetPathForProfile(slug);
        if (File.Exists(path))
        {
            var own = TaskbarSettingsStore.Load(path);
            own.ProfileSlug = slug;
            return own;
        }

        // Première association : copie profonde (aller-retour JSON) de la barre
        // ACTUELLE (profil actif, sinon les globaux) comme point de départ —
        // le profil diverge ensuite librement dans son propre fichier.
        TaskbarSettings clone;
        // Au démarrage (actif pas encore chargé), _activeTaskbarSettings vaut les
        // défauts : on clone alors les réglages GLOBAUX, jamais ces défauts.
        var source = _activeTaskbarLoaded ? _activeTaskbarSettings : null;
        if (source is not null)
        {
            string tmp = Path.Combine(Path.GetTempPath(), "desksphere-taskbar-clone-" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                TaskbarSettingsStore.Save(source, tmp);
                clone = TaskbarSettingsStore.Load(tmp);
            }
            catch
            {
                clone = TaskbarSettingsStore.Load();
            }
            finally
            {
                try { File.Delete(tmp); } catch { /* temporaire */ }
            }
        }
        else
        {
            clone = TaskbarSettingsStore.Load();
        }
        clone.ProfileSlug = slug;
        clone.IconPlacements ??= new List<IconPlacement>();
        try { TaskbarSettingsStore.Save(clone); }
        catch (Exception ex) { FileLog.Write("taskbar", $"Clonage des réglages de barre pour {slug} non persisté : {ex.Message}"); }
        FileLog.Write("taskbar", $"Barre du profil {slug} initialisée depuis la barre actuelle");
        return clone;
    }

    /// <summary>
    /// Suit le profil ACTIF : à chaque bascule, charger/appliquer settings-{slug}.json
    /// du nouveau profil (profil sans barre, dock rose, 2 docks… chacun le sien).
    /// Appelé au tick de synchro VD (200 ms) et juste après un Basculer — couvre
    /// les bascules app, tray et Ctrl+Win+Flèches, qui écrivent meta activeProfileId.
    /// </summary>
    private void SyncTaskbarProfile(string? slug)
    {
        if (string.Equals(slug, _activeTaskbarSlug, StringComparison.Ordinal)) return;

        // Ne pas ressusciter le fichier d'un profil supprimé entre-temps.
        bool outgoingExists = _activeTaskbarSettings.ProfileSlug is null
            || _store.GetProfile(_activeTaskbarSettings.ProfileSlug) is not null;
        if (outgoingExists)
        {
            try { TaskbarSettingsStore.Save(_activeTaskbarSettings); }
            catch (Exception ex) { FileLog.Write("taskbar", $"Sauvegarde du profil sortant échouée : {ex.Message}"); }
        }

        _activeTaskbarSlug = slug;
        _activeTaskbarSettings = LoadTaskbarSettingsForProfile(slug);
        _activeTaskbarLoaded = true;
        _taskbarHost.Apply(_activeTaskbarSettings);

        // Décaler les icônes qui seraient dans la zone réservée de la nouvelle position de taskbar.
        var syncProfile = _store.GetProfile(slug ?? string.Empty);
        if (syncProfile is not null)
            AppliquerRésolutionCollision(syncProfile.Id);

        // Le panneau, s'il est ouvert sur le profil actif, doit suivre le
        // changement de profil (sinon son sélecteur resterait sur l'ancienne
        // position/taille). On ne synchro pas les réglages si le panneau est
        // ouvert : il édite un clone, et les modifs ne reviennent que via « Appliquer ».
        if (!_isDesktopSettingsOpen &&
            string.Equals(_selected?.Slug, _activeTaskbarSlug, StringComparison.Ordinal))
        {
            DesktopSettingsOverlay.SyncTaskbarSettings(_activeTaskbarSettings);
        }
        
        // If we're editing the active profile, update the local settings object
        if (string.Equals(_taskbarProfileSlug, _activeTaskbarSlug, StringComparison.Ordinal))
        {
            _taskbarSettings = _activeTaskbarSettings;
        }
        
        FileLog.Write("taskbar", $"Barre des tâches du profil {slug ?? "(global)"} chargée");
    }

    /// <summary>Persiste l'édition courante dans SON fichier profil ; applique en direct seulement si c'est le profil actif.</summary>
    private void PersistTaskbarSettings()
    {
        try { TaskbarSettingsStore.Save(_taskbarSettings); }
        catch (Exception ex) { FileLog.Write("taskbar", $"Réglages barre des tâches non persistés : {ex.Message}"); }
        if (string.Equals(_taskbarProfileSlug, _activeTaskbarSlug, StringComparison.Ordinal))
        {
            _activeTaskbarSettings = _taskbarSettings;
            _taskbarHost.Apply(_taskbarSettings);

            // Décaler les icônes qui seraient dans la zone réservée de la taskbar.
            var persistProfileId = ActiveProfileId() ?? _store.GetProfile(_activeTaskbarSlug ?? string.Empty)?.Id;
            if (persistProfileId is not null)
                AppliquerRésolutionCollision(persistProfileId);
        }
        RefreshDesktopPreview();
    }

    /// <summary>
    /// Persiste les changements venus de la barre elle-même (épinglages, ordre,
    /// placements libres) : ils concernent toujours le profil ACTIF, jamais
    /// celui en cours d'édition s'il est différent.
    /// </summary>
    private void PersistActiveTaskbarSettings()
    {
        try { TaskbarSettingsStore.Save(_activeTaskbarSettings); }
        catch (Exception ex) { FileLog.Write("taskbar", $"Réglages barre active non persistés : {ex.Message}"); }
        // La barre réelle appartient au profil actif. Si l'aperçu montre ce profil,
        // il doit suivre immédiatement l'ordre/les placements modifiés sur la barre ;
        // s'il montre un autre profil, on ne touche pas à ses réglages.
        if (string.Equals(_selected?.Slug, _activeTaskbarSlug, StringComparison.Ordinal))
        {
            _taskbarSettings = _activeTaskbarSettings;
            RefreshDesktopPreview();
        }
    }

    /// <summary>Resynchronise l'objet sélectionné (onglet Profil) après un changement de lien VD externe à lui.</summary>
    private void SyncSelectedVdGuid(DesktopProfile profile)
    {
        if (_selected?.Id != profile.Id) return;
        _selected.VirtualDesktopGuid = profile.VirtualDesktopGuid;
        _loadedVdGuid = profile.VirtualDesktopGuid;
    }

    // ---------- Icônes par profil (visibilité) ----------

    private static string? ResolveItemPath(DesktopCatalogItem item, System.Collections.Generic.IEnumerable<string?> dirs)
    {
        foreach (string? dir in dirs)
        {
            if (string.IsNullOrWhiteSpace(dir)) continue;
            string candidate = Path.Combine(dir, item.FileName);
            if (File.Exists(candidate) || Directory.Exists(candidate)) return candidate;
        }
        return null;
    }

    /// <summary>Icône de dossier via le shell (SHGetFileInfo avec FILE_ATTRIBUTE_DIRECTORY).</summary>
    private static global::System.Drawing.Icon? ShellFolderIcon()
    {
        if (ShellGetFileInfo(null, 0x10 /* FILE_ATTRIBUTE_DIRECTORY */, out var info, (uint)Marshal.SizeOf<ShellFileInfo>(), 0x100 /* SHGFI_ICON */ | 0x10 /* SHGFI_USEFILEATTRIBUTES */) != IntPtr.Zero
            && info.Icon != IntPtr.Zero)
        {
            try { return global::System.Drawing.Icon.FromHandle(info.Icon); }
            finally { DestroyIcon(info.Icon); }
        }
        return null;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShellFileInfo
    {
        public IntPtr Icon;
        public IntPtr iIcon;
        public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string DisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string TypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr ShellGetFileInfo(string? path, uint attributes, out ShellFileInfo info, uint size, uint flags);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr handle);

    /// <summary>Vraie icône du fichier via le shell (pour un .lnk : celle de sa cible), convertie en ImageSource WPF gelée (cache par chemin).</summary>
    private System.Windows.Media.ImageSource? ExtractIconImage(string path)
    {
        if (_iconImageCache.TryGetValue(path, out var cached)) return cached;
        System.Windows.Media.ImageSource? result = null;
        try
        {
            // ExtractAssociatedIcon ne retourne rien pour les dossiers (pas de gestionnaire
            // shell enregistrable) ni pour certains fichiers sans type reconnu. On fournit
            // donc un visuel de repli pour que chaque entrée du catalogue ait une icône.
            global::System.Drawing.Icon? icon;
            if (Directory.Exists(path))
            {
                icon = ShellFolderIcon();
            }
            else
            {
                icon = global::System.Drawing.Icon.ExtractAssociatedIcon(path);
                if (icon is null) icon = global::System.Drawing.SystemIcons.Application;
            }
            result = IconToImageSource(icon);
        }
        catch { result = null; }
        _iconImageCache[path] = result;
        return result;
    }

    private static System.Windows.Media.ImageSource? IconToImageSource(global::System.Drawing.Icon? icon)
    {
        if (icon is null) return null;
        using var bmp = icon.ToBitmap();
        using var ms = new MemoryStream();
        bmp.Save(ms, global::System.Drawing.Imaging.ImageFormat.Png);
        ms.Position = 0;
        var bi = new BitmapImage();
        bi.BeginInit();
        bi.CacheOption = BitmapCacheOption.OnLoad;
        bi.StreamSource = ms;
        bi.EndInit();
        bi.Freeze();
        return bi;
    }

    private void LoadIconCatalog()
    {
        // Icon catalog management moved to IconsSettingsDialog modal.
        // This method is kept for any external callers but does nothing.
        if (_selected is null) return;
        RefreshDesktopPreview();
    }

    // IconVm_PropertyChanged removed - icon visibility now managed in IconsSettingsDialog

    /// <summary>
    /// Demande « Envoyer vers → DeskSphere – Ajouter au profil N » (thread UI, via pipe ou lancement à froid).
    /// Rend l'élément visible dans le profil cible — immédiatement réconcilié si c'est le profil actif
    /// et que l'élément était déjà un élément du Bureau ; sinon le planner l'appliquera à la bascule.
    /// </summary>
    private (bool Ok, string Message) HandleAddToProfileRequest(AddToProfileRequest request)
    {
        try
        {
            var target = _store.GetProfile(request.ProfileKey);
            if (target is null)
                return (false, Loc.Format("SendTo_ProfileNotFoundFormat", request.ProfileKey));
            if (!File.Exists(request.SourcePath) && !Directory.Exists(request.SourcePath))
                return (false, Loc.Format("SendTo_ItemNotFoundFormat", request.SourcePath));

            var result = _iconVisibility.AddItemToProfile(_store, target, request.SourcePath);

            if (result.Outcome == AddToProfileOutcome.KnownDesktopItem && ActiveProfileId() == target.Id)
            {
                // Profil actif + élément déjà sur le Bureau : staging immédiat (sortie du stash
                // si nécessaire) + restauration des positions, comme un toggle de l'onglet Icônes.
                _orchestrator.SetActiveIconVisibility(target, result.ItemKey, true);
            }

            // S'assurer que l'icône ajoutée a une position dans le layout avant l'anti-collision,
            // sinon elle apparaît à (0,0) — sous la taskbar ou sur une autre icône.
            if (ActiveProfileId() == target.Id)
                AssurerPositionIcône(target.Id, result.ItemKey);

            // Anti-collision : icône ↔ taskbar (priorité à la barre) et icône ↔ icône.
            if (ActiveProfileId() == target.Id)
                AppliquerRésolutionCollision(target.Id);

            // Rafraîchir l'aperçu en direct après ajout d'icône.
            Dispatcher.BeginInvoke(new Action(RefreshDesktopPreview), DispatcherPriority.Background);

            _store.Audit("icons.addToProfile", JsonSerializer.Serialize(new
            {
                target.Slug,
                result.ItemKey,
                Outcome = result.Outcome.ToString(),
                request.SourcePath,
            }));
            FileLog.Write("sendto", $"Ajout profil {target.Slug}, élément {request.SourcePath} -> {result.Message}");
            _tray.Notify("DeskSphere", result.Message);
            if (_selected is not null) LoadIconCatalog();
            return (true, result.Message);
        }
        catch (Exception ex)
        {
            FileLog.Write("sendto", $"Ajout échoué ({request.SourcePath} -> profil {request.ProfileKey}) : {ex.Message}");
            _tray.Notify(Loc.Get("Tray_FailureTitle"), ex.Message);
            return (false, ex.Message);
        }
    }

    private void RestoreOriginalFolder_Click(object sender, RoutedEventArgs e)
    {
        string? original = _store.GetMeta("desktopFolder.beforeFirstSwitch");
        if (string.IsNullOrWhiteSpace(original))
        {
            SetStatus(Loc.Get("Status_NoOriginalFolderSaved"));
            return;
        }

        try
        {
            // 1) Registre sur le dossier d'origine (+ redémarrage Explorer seulement si
            //    le registre pointait encore sur un dossier de profil legacy).
            string? current = _folders.GetCurrentDesktopFolder();
            bool registryFixed = false;
            if (!string.Equals(current, original, StringComparison.OrdinalIgnoreCase))
            {
                if (!_folders.TrySetDesktopFolder(original, force: true))
                {
                    SetStatus(Loc.Get("Status_RestoreRefused"));
                    RefreshState();
                    return;
                }
                registryFixed = true;
            }

            // 2) Toutes les icônes rangées dans les stashs reviennent sur le bureau.
            int restored = _iconVisibility.RestoreAllStashed(_store);
            _folders.RefreshDesktopView(original);

            // 3) Plus aucun profil n'est « actif » au sens staging.
            _store.SetMeta("activeProfileId", "");
            _store.Audit("folder.restored", JsonSerializer.Serialize(new { original, restored, registryFixed }));
            if (registryFixed) DesktopFolderService.RestartExplorer();
            _iconVisibility.ScanCatalog(_store, null);
            SetStatus(Loc.Format("Status_OriginalRestoredFormat", original, restored));
        }
        catch (Exception ex)
        {
            SetStatus(Loc.Format("Status_RestoreFailedFormat", ex.Message));
            FileLog.Write("folder", $"Restauration d'origine échouée : {ex.Message}");
        }
        RefreshState();
    }

    private void Backup_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "Base SQLite (*.db)|*.db",
            FileName = $"desksphere-backup-{DateTime.Now:yyyyMMdd-HHmm}.db",
            Title = Loc.Get("Dialog_BackupTitle"),
        };
        if (dlg.ShowDialog() != true) return;
        _store.BackupTo(dlg.FileName);
        SetStatus(Loc.Format("Status_DbSavedFormat", dlg.FileName));
    }

    // ---------- Divers ----------

    /// <summary>Sélectionne par slug (les instances de ListProfiles sont nouvelles à chaque refresh, pas d'Equals métier).</summary>
    private void SelectProfileBySlug(string slug)
    {
        for (int i = 0; i < ProfilesList.Items.Count; i++)
        {
            if ((ProfilesList.Items[i] as DesktopProfile)?.Slug == slug)
            {
                ProfilesList.SelectedIndex = i;
                return;
            }
        }
    }

    private string? ActiveProfileId()
    {
        string? id = _store.GetMeta("activeProfileId");
        return string.IsNullOrWhiteSpace(id) ? null : id;
    }

    private void SetStatus(string text) => StatusText.Text = text;

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "…";

    // ---------- Paramètres (thème + accent) ----------

    /// <summary>Retire les raccourcis « Envoyer » des profils (désactivé pour l'instant, pas de régénération).</summary>
    private void SyncSendToShortcuts()
    {
        try
        {
            SendToShortcuts.RemoveAll();
        }
        catch (Exception ex)
        {
            FileLog.Write("sendto", $"Retrait des raccourcis « Envoyer vers » échoué : {ex.Message}");
        }
    }

    // ----- Bundles de couleurs -----

    private record BundleColors(string Name, string Accent, string Bg, string Surface, string Panel, string Foreground,
        string Muted, string Border, string BorderHover);

    private static readonly Dictionary<string, BundleColors> Bundles = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Classique"] = new BundleColors("Classique", "#6366F1", "#0A0B10", "#14151B", "#1E1F26", "#F5F5F5",
            "#9CA0A8", "#2C2E36", "#3E4049"),
        ["Sunrise"] = new BundleColors("Sunrise", "#F59E0B", "#FFF7ED", "#FED7AA", "#FFEDD5", "#7C2D12",
            "#C2410C", "#FDBA74", "#FB923C"),
        ["Forest"] = new BundleColors("Forest", "#10B981", "#ECFDF5", "#D1FAE5", "#A7F3D0", "#064E3B",
            "#047857", "#86EFAC", "#34D399"),
        ["Ocean"] = new BundleColors("Ocean", "#0EA5E9", "#F0F9FF", "#E0F2FE", "#BAE6FD", "#0C4A6E",
            "#0369A1", "#7DD3FC", "#38BDF8"),
        ["Midnight"] = new BundleColors("Midnight", "#A855F7", "#0B0C10", "#14161C", "#1E1F2B", "#F3E8FF",
            "#A78BFA", "#2E1065", "#6D28D9"),
        ["Aurora"] = new BundleColors("Aurora", "#EC4899", "#0A0A0C", "#141418", "#1E1E26", "#F9A8D4",
            "#C45499", "#2C2C36", "#3E3E49"),
    };

    private void ApplyBundle(string bundleKey)
    {
        if (!Bundles.TryGetValue(bundleKey, out var bc)) return;

        var resources = Application.Current.Resources;

        SetColor(resources, "DsAccentColor", ParseHex(bc.Accent));
        SetColor(resources, "DsBgColor", ParseHex(bc.Bg));
        SetColor(resources, "DsSurfaceColor", ParseHex(bc.Surface));
        SetColor(resources, "DsPanelColor", ParseHex(bc.Panel));
        SetColor(resources, "DsForegroundColor", ParseHex(bc.Foreground));
        SetColor(resources, "DsMutedColor", ParseHex(bc.Muted));
        SetColor(resources, "DsBorderColor", ParseHex(bc.Border));
        SetColor(resources, "DsBorderHoverColor", ParseHex(bc.BorderHover));

        // Déduire les variantes accent à partir de la couleur principale
        var accent = ParseHex(bc.Accent);
        byte r = (byte)Math.Max(0, accent.R - 20);
        byte g = (byte)Math.Max(0, accent.G - 20);
        byte b = (byte)Math.Max(0, accent.B - 20);
        SetColor(resources, "DsAccentHoverColor", r, g, b);
        r = (byte)Math.Max(0, accent.R - 40);
        g = (byte)Math.Max(0, accent.G - 40);
        b = (byte)Math.Max(0, accent.B - 40);
        SetColor(resources, "DsAccentActiveColor", r, g, b);

        // Déterminer le mode thème associé (clair pour Sunrise/Forest/Ocean, sombre pour les autres)
        string theme = bundleKey == "Sunrise" || bundleKey == "Forest" || bundleKey == "Ocean" ? "Light" : "Dark";
        _currentTheme = theme;

        RecreateBrushes(resources);
        ForceVisualRefresh(this);
        ApplyWindowCaptionColor();
    }

    private static System.Windows.Media.Color ParseHex(string hex)
    {
        var c = System.Windows.Media.ColorConverter.ConvertFromString(hex) as System.Windows.Media.Color?;
        return c ?? System.Windows.Media.Colors.Indigo;
    }

    private void ApplyTheme(string mode)
    {
        var resources = Application.Current.Resources;
        if (mode == "Light")
        {
            SetColor(resources, "DsBgColor", 243, 244, 246);
            SetColor(resources, "DsSurfaceColor", 229, 231, 235);
            SetColor(resources, "DsPanelColor", 255, 255, 255);
            SetColor(resources, "DsForegroundColor", 17, 24, 39);
            SetColor(resources, "DsMutedColor", 107, 114, 128);
            SetColor(resources, "DsBorderColor", 209, 213, 219);
            SetColor(resources, "DsBorderHoverColor", 156, 163, 175);
        }
        else if (mode == "System")
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                bool isLight = key?.GetValue("AppsUseLightTheme") is int v && v == 1;
                ApplyTheme(isLight ? "Light" : "Dark");
            }
            catch { ApplyTheme("Dark"); }
            return;
        }
        else // Dark
        {
            SetColor(resources, "DsBgColor", 10, 11, 16);
            SetColor(resources, "DsSurfaceColor", 20, 21, 27);
            SetColor(resources, "DsPanelColor", 30, 31, 38);
            SetColor(resources, "DsForegroundColor", 245, 245, 245);
            SetColor(resources, "DsMutedColor", 156, 160, 168);
            SetColor(resources, "DsBorderColor", 44, 46, 54);
            SetColor(resources, "DsBorderHoverColor", 62, 64, 73);
        }

        RecreateBrushes(resources);
        ForceVisualRefresh(this);
        ApplyWindowCaptionColor();
    }

    private void ApplyAccentColor(string hex)
    {
        var color = System.Windows.Media.ColorConverter.ConvertFromString(hex) as System.Windows.Media.Color?;
        if (color is null) return;

        var resources = Application.Current.Resources;
        SetColor(resources, "DsAccentColor", color.Value.R, color.Value.G, color.Value.B);
        byte r = (byte)Math.Max(0, color.Value.R - 20);
        byte g = (byte)Math.Max(0, color.Value.G - 20);
        byte b = (byte)Math.Max(0, color.Value.B - 20);
        SetColor(resources, "DsAccentHoverColor", r, g, b);
        r = (byte)Math.Max(0, color.Value.R - 40);
        g = (byte)Math.Max(0, color.Value.G - 40);
        b = (byte)Math.Max(0, color.Value.B - 40);
        SetColor(resources, "DsAccentActiveColor", r, g, b);

        RecreateBrushes(resources);
        ForceVisualRefresh(this);
        ApplyWindowCaptionColor();
    }

    private static void SetColor(System.Windows.ResourceDictionary resources, string key, byte r, byte g, byte b)
    {
        resources[key] = System.Windows.Media.Color.FromRgb(r, g, b);
    }

    private static void SetColor(System.Windows.ResourceDictionary resources, string key, System.Windows.Media.Color color)
    {
        resources[key] = color;
    }

    /// <summary>Recrée tous les SolidColorBrush dans le dictionnaire avec les couleurs actuelles.</summary>
    private static void RecreateBrushes(System.Windows.ResourceDictionary resources)
    {
        var mappings = new[]
        {
            ("DsBackground", "DsBgColor"),
            ("DsSurface", "DsSurfaceColor"),
            ("DsPanel", "DsPanelColor"),
            ("DsBorder", "DsBorderColor"),
            ("DsBorderHover", "DsBorderHoverColor"),
            ("DsForeground", "DsForegroundColor"),
            ("DsTextLight", "DsTextLightColor"),
            ("DsMuted", "DsMutedColor"),
            ("DsAccent", "DsAccentColor"),
            ("DsAccentHover", "DsAccentHoverColor"),
            ("DsAccentActive", "DsAccentActiveColor"),
            ("DsSuccess", "DsSuccessColor"),
            ("DsDanger", "DsDangerColor"),
            ("DsWarning", "DsWarningColor"),
        };
        foreach (var (brushKey, colorKey) in mappings)
        {
            if (resources[colorKey] is System.Windows.Media.Color color)
            {
                resources[brushKey] = new System.Windows.Media.SolidColorBrush(color);
            }
        }
        if (resources["DsAccentColor"] is System.Windows.Media.Color accent)
        {
            resources["DsAccentSoft"] = new System.Windows.Media.SolidColorBrush(accent) { Opacity = 0.16 };
            resources["DsAccentForeground"] = GetAccentForeground(accent);
        }
    }

    private static Brush GetAccentForeground(Color color)
    {
        static double Linear(byte channel)
        {
            double value = channel / 255.0;
            return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }

        double luminance = 0.2126 * Linear(color.R) + 0.7152 * Linear(color.G) + 0.0722 * Linear(color.B);
        return luminance > 0.179 ? Brushes.Black : Brushes.White;
    }

    /// <summary>Force le rafraîchissement complet de l'arbre visuel pour que DynamicResource se ré-évalue.</summary>
    private static void ForceVisualRefresh(System.Windows.DependencyObject root)
    {
        if (root == null) return;

        // Invalider tout l'arbre visuel
        InvalidateVisualTree(root);

        // Forcer la mise à jour du layout
        if (root is System.Windows.FrameworkElement fe)
        {
            fe.UpdateLayout();
        }

        // Rafraîchir la fenêtre principale
        var mainWindow = Application.Current.MainWindow;
        if (mainWindow != null && mainWindow != root)
        {
            mainWindow.InvalidateVisual();
            mainWindow.UpdateLayout();
        }
    }

    private static void InvalidateVisualTree(System.Windows.DependencyObject root)
    {
        if (root == null) return;
        int children = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < children; i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is System.Windows.FrameworkElement fe)
            {
                fe.InvalidateVisual();
                fe.UpdateLayout();
            }
            InvalidateVisualTree(child);
        }
        if (root is System.Windows.FrameworkElement feRoot)
        {
            feRoot.InvalidateVisual();
            feRoot.UpdateLayout();
        }
    }

    /// <summary>Colore la barre de titre de la fenêtre (DWM) avec la couleur de fond de l'app (noir en thème sombre).</summary>
    private void ApplyWindowCaptionColor()
    {
        try
        {
            var brush = Application.Current.Resources["DsBackground"] as System.Windows.Media.SolidColorBrush;
            if (brush is null) return;
            var c = brush.Color;
            // COLORREF = 0x00BBGGR
            uint colorRef = (uint)(c.B << 16 | c.G << 8 | c.R);
            var hwnd = new WindowInteropHelper(this).EnsureHandle();
            DwmSetWindowAttribute(hwnd, DWMWA_CAPTION_COLOR, ref colorRef, sizeof(uint));
            DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref colorRef, sizeof(uint));
        }
        catch
        {
            // DWM non disponible ou ancienne version de Windows : on garde le thème système
        }
    }

    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        if (WindowState == WindowState.Minimized)
        {
            Hide();
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        var force = App.ForceExit;
        FileLog.Write("window", $"OnClosing appelé : ForceExit={force}, e.Cancel={e.Cancel}");
        if (!force)
        {
            e.Cancel = true;
            Hide();
            SetStatus(Loc.Get("Status_HiddenToTray"));
            FileLog.Write("window", "Fenêtre masquée (Hide) — processus reste en vie dans le tray");
            return;
        }
        FileLog.Write("window", "ForceExit=true — fermeture réelle de la fenêtre");
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        FileLog.Write("window", "OnClosed appelé — arrêt des timers et des ressources");
        _vdSyncTimer.Stop();
        _layoutCaptureTimer.Stop();
        _tray.Dispose();
        _virtualDesktops.Dispose();
        _store.Dispose();
        base.OnClosed(e);
        FileLog.Write("window", "OnClosed terminé — ressources libérées");
    }

    /// <summary>
    /// Charge le catalogue : fonds fournis (Assets près de l'exe) + fonds ajoutés par
    /// l'utilisateur (%LocalAppData%\DeskSphere\Wallpapers, persistants). En cas de nom
    /// identique, la version utilisateur masque la version fournie (dédoublonnage par nom).
    /// </summary>
    private void LoadAvailableWallpapers()
    {
        try
        {
            AvailableWallpapers.Clear();
            // Dossier Assets/Wallpapers à côté de l'exécutable (fonds fournis)
            var exeDir = Path.GetDirectoryName(AppContext.BaseDirectory) ?? AppContext.BaseDirectory;
            var bundledDir = Path.Combine(exeDir, "Assets", "Wallpapers");
            if (!Directory.Exists(bundledDir))
            {
                // Fallback : essayer depuis le répertoire de travail courant
                bundledDir = Path.Combine(Environment.CurrentDirectory, "Assets", "Wallpapers");
            }

            Directory.CreateDirectory(DeskPaths.WallpapersDir);

            // Dédoublonnage par nom de fichier : l'utilisateur d'abord (prioritaire).
            var byName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var dir in new[] { DeskPaths.WallpapersDir, bundledDir })
            {
                if (!Directory.Exists(dir)) continue;
                foreach (var file in Directory.GetFiles(dir, "*.*")
                    .Where(f => f.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)
                             || f.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase)
                             || f.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
                             || f.EndsWith(".bmp", StringComparison.OrdinalIgnoreCase)))
                {
                    byName.TryAdd(Path.GetFileName(file), file);
                }
            }

            foreach (var file in byName.Values.OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase))
            {
                AvailableWallpapers.Add(new WallpaperItem
                {
                    DisplayName = Path.GetFileNameWithoutExtension(file),
                    FullPath = file
                });
            }

            FileLog.Write("wallpapers", $"{AvailableWallpapers.Count} fond(s) d'écran chargé(s) (fournis + utilisateur)");

            // Précharge les miniatures en arrière-plan : décodage à taille réduite
            // (cache WallpaperThumbs), assignées progressivement au fur et à mesure.
            // L'onglet s'ouvre alors immédiatement au lieu d'attendre le décodage
            // pleine résolution de toutes les images sur le thread UI.
            foreach (var item in AvailableWallpapers.ToList())
                PreloadWallpaperThumbnail(item);
        }
        catch (Exception ex)
        {
            FileLog.Write("wallpapers", $"Échec du chargement des fonds d'écran : {ex.Message}");
        }
    }

    /// <summary>Ajoute un fichier de fond d'écran au catalogue (copie dans le dossier utilisateur).</summary>
    public void AddWallpaperFile(string filePath)
    {
        try
        {
            Directory.CreateDirectory(DeskPaths.WallpapersDir);

            // Déjà dans le catalogue (même chemin) : rien à faire.
            if (AvailableWallpapers.Any(w => string.Equals(w.FullPath, filePath, StringComparison.OrdinalIgnoreCase)))
            {
                return;
            }

            string dest = Path.Combine(DeskPaths.WallpapersDir, Path.GetFileName(filePath));
            if (!string.Equals(filePath, dest, StringComparison.OrdinalIgnoreCase))
            {
                // Nom déjà pris dans le dossier utilisateur : suffixe « (2) », « (3) »…
                if (File.Exists(dest))
                {
                    string name = Path.GetFileNameWithoutExtension(dest);
                    string ext = Path.GetExtension(dest);
                    int i = 2;
                    string candidate;
                    do { candidate = Path.Combine(DeskPaths.WallpapersDir, $"{name} ({i++}){ext}"); }
                    while (File.Exists(candidate));
                    dest = candidate;
                }
                File.Copy(filePath, dest, overwrite: false);
            }

            var item = new WallpaperItem
            {
                DisplayName = Path.GetFileNameWithoutExtension(dest),
                FullPath = dest
            };

            // Insertion triée par nom + retrait d'un éventuel doublon fourni de même nom.
            int idx = AvailableWallpapers.ToList()
                .FindIndex(w => string.Compare(w.DisplayName, item.DisplayName, StringComparison.OrdinalIgnoreCase) > 0);
            if (idx < 0) idx = AvailableWallpapers.Count;
            AvailableWallpapers.Insert(idx, item);
            for (int i = AvailableWallpapers.Count - 1; i >= 0; i--)
            {
                if (i != idx && string.Equals(AvailableWallpapers[i].DisplayName, item.DisplayName, StringComparison.OrdinalIgnoreCase))
                    AvailableWallpapers.RemoveAt(i);
            }

            PreloadWallpaperThumbnail(item);
            RefreshWallpaperBadge();
            FileLog.Write("wallpapers", $"Ajout utilisateur : {dest}");
        }
        catch (Exception ex)
        {
            FileLog.Write("wallpapers", $"Ajout échoué ({filePath}) : {ex.Message}");
            throw;
        }
    }

    /// <summary>Supprime un fond d'écran du catalogue et du disque.</summary>
    public void DeleteWallpaperFile(string fullPath)
    {
        try
        {
            if (File.Exists(fullPath)) File.Delete(fullPath);
        }
        catch (Exception ex)
        {
            FileLog.Write("wallpapers", $"Suppression fichier échouée : {ex.Message}");
            throw;
        }

        WallpaperThumbs.Delete(fullPath);
        var itemToRemove = AvailableWallpapers.FirstOrDefault(w => string.Equals(w.FullPath, fullPath, StringComparison.OrdinalIgnoreCase));
        if (itemToRemove is not null)
            AvailableWallpapers.Remove(itemToRemove);

        // Retirer le fond des profils qui l'utilisaient.
        foreach (var p in _store.ListProfiles())
        {
            if (string.Equals(p.WallpaperPath, fullPath, StringComparison.OrdinalIgnoreCase))
            {
                p.WallpaperPath = null;
                _store.UpsertProfile(p);
            }
        }
        if (_selected is not null && string.Equals(_selected.WallpaperPath, fullPath, StringComparison.OrdinalIgnoreCase))
            _selected.WallpaperPath = null;

        RefreshWallpaperBadge();
        FileLog.Write("wallpapers", $"Suppression : {fullPath}");
    }

    /// <summary>Sauvegarde un profil dans la base de données.</summary>
    public void SaveProfile(DesktopProfile profile)
    {
        _store.UpsertProfile(profile);
    }

    /// <summary>Recharge le catalogue des fonds d'écran (vide d'abord). Utilisé par le panneau d'édition si le catalogue est vide.</summary>
    public void ReloadAvailableWallpapers()
    {
        try { LoadAvailableWallpapers(); }
        catch (Exception ex) { FileLog.Write("wallpapers", $"Rechargement catalogue échoué : {ex.Message}"); }
    }

    /// <summary>Décode la miniature (cache WallpaperThumbs) en arrière-plan et l'assigne à l'item dès qu'elle est prête.</summary>
    public void PreloadWallpaperThumbnailPublic(WallpaperItem item) => PreloadWallpaperThumbnail(item);

    private void PreloadWallpaperThumbnail(WallpaperItem item)
    {
        _ = Task.Run(async () =>
        {
            var thumb = WallpaperThumbs.GetOrCreate(item.FullPath, 400);
            if (thumb == null) return;
            await Dispatcher.InvokeAsync(
                () => item.Thumbnail = thumb, DispatcherPriority.Background);
        });
    }

    /// <summary>Ajoute un fond d'écran choisi dans l'explorateur : copie dans le dossier utilisateur, entrée au catalogue, miniature en cache.</summary>
    private void AddWallpaper_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = Loc.Get("Dialog_ChooseWallpaper"),
            Filter = Loc.Get("Dialog_ImageFilter"),
            Multiselect = false
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            Directory.CreateDirectory(DeskPaths.WallpapersDir);

            // Déjà dans le catalogue (même chemin) : rien à faire.
            if (AvailableWallpapers.Any(w => string.Equals(w.FullPath, dlg.FileName, StringComparison.OrdinalIgnoreCase)))
            {
                SetStatus(Loc.Get("Status_WallpaperAlreadyInCatalog"));
                return;
            }

            string dest = Path.Combine(DeskPaths.WallpapersDir, Path.GetFileName(dlg.FileName));
            if (!string.Equals(dlg.FileName, dest, StringComparison.OrdinalIgnoreCase))
            {
                // Nom déjà pris dans le dossier utilisateur : suffixe « (2) », « (3) »…
                if (File.Exists(dest))
                {
                    string name = Path.GetFileNameWithoutExtension(dest);
                    string ext = Path.GetExtension(dest);
                    int i = 2;
                    string candidate;
                    do { candidate = Path.Combine(DeskPaths.WallpapersDir, $"{name} ({i++}){ext}"); }
                    while (File.Exists(candidate));
                    dest = candidate;
                }
                File.Copy(dlg.FileName, dest, overwrite: false);
            }

            var item = new WallpaperItem
            {
                DisplayName = Path.GetFileNameWithoutExtension(dest),
                FullPath = dest
            };

            // Insertion triée par nom + retrait d'un éventuel doublon fourni de même nom.
            int idx = AvailableWallpapers.ToList()
                .FindIndex(w => string.Compare(w.DisplayName, item.DisplayName, StringComparison.OrdinalIgnoreCase) > 0);
            if (idx < 0) idx = AvailableWallpapers.Count;
            AvailableWallpapers.Insert(idx, item);
            for (int i = AvailableWallpapers.Count - 1; i >= 0; i--)
            {
                if (i != idx && string.Equals(AvailableWallpapers[i].DisplayName, item.DisplayName, StringComparison.OrdinalIgnoreCase))
                    AvailableWallpapers.RemoveAt(i);
            }

            PreloadWallpaperThumbnail(item);
            RefreshWallpaperBadge();
            SetStatus(Loc.Format("Status_WallpaperAddedFormat", item.DisplayName));
            FileLog.Write("wallpapers", $"Ajout utilisateur : {dest}");
        }
        catch (Exception ex)
        {
            SetStatus(Loc.Format("Status_WallpaperAddFailedFormat", ex.Message));
            FileLog.Write("wallpapers", $"Ajout échoué ({dlg.FileName}) : {ex.Message}");
        }
    }

    /// <summary>Menu « ⋮ » d'une miniature : renommage et suppression du fond d'écran (et de sa miniature en cache).</summary>
    private void WallpaperOptions_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true; // ne pas déclencher l'application du fond d'écran (bouton parent)
        if (sender is not Button btn || btn.Tag is not WallpaperItem item) return;

        var menu = new ContextMenu();
        var rename = new MenuItem { Header = Loc.Get("Common_Rename") };
        rename.Click += (_, _) => RenameWallpaper(item);
        menu.Items.Add(rename);
        menu.Items.Add(new Separator());
        var delete = new MenuItem { Header = Loc.Get("Common_Delete") };
        if (TryFindResource("DsDanger") is System.Windows.Media.Brush dangerBrush)
            delete.Foreground = dangerBrush;
        delete.Click += (_, _) => DeleteWallpaper(item);
        menu.Items.Add(delete);
        menu.PlacementTarget = btn;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    /// <summary>Petite fenêtre modale de saisie d'un nouveau nom (sans extension), pré-remplie avec le nom actuel.</summary>
    private string? PromptWallpaperName(string currentName)
    {
        var box = new TextBox { Text = currentName, MinWidth = 320 };
        if (TryFindResource("Ds.Input.Text") is Style textStyle) box.Style = textStyle;

        var ok = new Button { Content = Loc.Get("Common_Rename"), IsDefault = true, Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(14, 6, 14, 6) };
        if (TryFindResource("Ds.Button.Primary") is Style primaryStyle) ok.Style = primaryStyle;
        var cancel = new Button { Content = Loc.Get("Common_Cancel"), IsCancel = true, Padding = new Thickness(14, 6, 14, 6) };
        if (TryFindResource("Ds.Button.Secondary") is Style secondaryStyle) cancel.Style = secondaryStyle;

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);

        var label = new TextBlock { Text = Loc.Get("Wallpaper_RenamePromptLabel"), Margin = new Thickness(0, 0, 0, 8) };
        if (TryFindResource("DsForeground") is System.Windows.Media.Brush fg) label.Foreground = fg;

        var panel = new StackPanel { Margin = new Thickness(18) };
        panel.Children.Add(label);
        panel.Children.Add(box);
        panel.Children.Add(buttons);

        var win = new Window
        {
            Title = Loc.Get("Wallpaper_RenameTitle"),
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            SizeToContent = SizeToContent.WidthAndHeight,
            Content = panel
        };
        if (TryFindResource("DsBackground") is System.Windows.Media.Brush bg) win.Background = bg;
        ok.Click += (_, _) => win.DialogResult = true;
        win.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };

        return win.ShowDialog() == true ? box.Text : null;
    }

    /// <summary>Renomme le fichier du fond d'écran (même dossier, même extension), met à jour profils et catalogue.</summary>
    private void RenameWallpaper(WallpaperItem item)
    {
        string oldPath = item.FullPath;
        string dir = Path.GetDirectoryName(oldPath) ?? "";
        string ext = Path.GetExtension(oldPath);
        string? newName;

        // Boucle de saisie : on redemande tant que le nom est invalide ou déjà pris.
        while (true)
        {
            string? input = PromptWallpaperName(item.DisplayName);
            if (input is null) return; // annulé

            newName = input.Trim().TrimEnd('.', ' ');
            if (newName.Length == 0)
            {
                MessageBox.Show(Loc.Get("Status_EmptyName"), Loc.Get("App_Name"), MessageBoxButton.OK, MessageBoxImage.Warning);
                continue;
            }
            if (newName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                MessageBox.Show(Loc.Get("Dialog_InvalidChars"), Loc.Get("App_Name"), MessageBoxButton.OK, MessageBoxImage.Warning);
                continue;
            }
            if (string.Equals(newName, item.DisplayName, StringComparison.Ordinal))
                return; // inchangé
            if (AvailableWallpapers.Any(w => !ReferenceEquals(w, item) && string.Equals(w.DisplayName, newName, StringComparison.OrdinalIgnoreCase)))
            {
                MessageBox.Show(Loc.Format("Dialog_WallpaperExistsFormat", newName), Loc.Get("App_Name"), MessageBoxButton.OK, MessageBoxImage.Warning);
                continue;
            }
            string destCheck = Path.Combine(dir, newName + ext);
            if (!string.Equals(destCheck, oldPath, StringComparison.OrdinalIgnoreCase) && File.Exists(destCheck))
            {
                MessageBox.Show(Loc.Format("Dialog_FileExistsFormat", newName + ext), Loc.Get("App_Name"), MessageBoxButton.OK, MessageBoxImage.Warning);
                continue;
            }
            break;
        }

        string dest = Path.Combine(dir, newName + ext);
        try
        {
            // Renommage en changeant uniquement la casse : passage par un nom temporaire
            // (le système de fichiers Windows est insensible à la casse).
            if (string.Equals(dest, oldPath, StringComparison.OrdinalIgnoreCase))
            {
                string tmp = Path.Combine(dir, $".desksphere-rename-{Guid.NewGuid():N}{ext}");
                File.Move(oldPath, tmp);
                File.Move(tmp, dest);
            }
            else
            {
                File.Move(oldPath, dest);
            }
        }
        catch (Exception ex)
        {
            SetStatus(Loc.Format("Status_RenameFailedFormat", ex.Message));
            FileLog.Write("wallpapers", $"Renommage échoué ({oldPath} → {dest}) : {ex.Message}");
            return;
        }

        WallpaperThumbs.Delete(oldPath);

        // Profils qui utilisaient l'ancien chemin : pointeurs mis à jour.
        bool wasSelectedProfile = _selected is not null
            && string.Equals(_selected.WallpaperPath, oldPath, StringComparison.OrdinalIgnoreCase);
        foreach (var p in _store.ListProfiles())
        {
            if (string.Equals(p.WallpaperPath, oldPath, StringComparison.OrdinalIgnoreCase))
            {
                p.WallpaperPath = dest;
                _store.UpsertProfile(p);
            }
        }
        if (wasSelectedProfile)
        {
            _selected!.WallpaperPath = dest;
        }

        item.FullPath = dest;
        item.DisplayName = newName;

        // Réinsertion triée dans le catalogue.
        AvailableWallpapers.Remove(item);
        int idx = AvailableWallpapers.ToList()
            .FindIndex(w => string.Compare(w.DisplayName, item.DisplayName, StringComparison.OrdinalIgnoreCase) > 0);
        if (idx < 0) idx = AvailableWallpapers.Count;
        AvailableWallpapers.Insert(idx, item);

        PreloadWallpaperThumbnail(item);
        RefreshWallpaperBadge();
        SetStatus(Loc.Format("Status_WallpaperRenamedFormat", newName));
        FileLog.Write("wallpapers", $"Renommage : {oldPath} → {dest}");
    }

    private void DeleteWallpaper(WallpaperItem item)
    {
        var confirm = MessageBox.Show(
            Loc.Format("Dialog_DeleteWallpaperConfirmFormat", item.DisplayName),
            Loc.Get("App_Name"), MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;

        try
        {
            if (File.Exists(item.FullPath)) File.Delete(item.FullPath);
        }
        catch (Exception ex)
        {
            SetStatus(Loc.Format("Status_DeleteFailedFormat", ex.Message));
            return;
        }

        WallpaperThumbs.Delete(item.FullPath);
        AvailableWallpapers.Remove(item);

        // Retirer le fond des profils qui l'utilisaient (dont le profil sélectionné).
        bool wasSelectedProfile = _selected is not null
            && string.Equals(_selected.WallpaperPath, item.FullPath, StringComparison.OrdinalIgnoreCase);
        foreach (var p in _store.ListProfiles())
        {
            if (string.Equals(p.WallpaperPath, item.FullPath, StringComparison.OrdinalIgnoreCase))
            {
                p.WallpaperPath = null;
                _store.UpsertProfile(p);
            }
        }
        if (wasSelectedProfile) _selected!.WallpaperPath = null;

        RefreshWallpaperBadge();
        SetStatus(Loc.Format("Status_WallpaperDeletedFormat", item.DisplayName));
        FileLog.Write("wallpapers", $"Suppression : {item.FullPath}");
    }

    private void WallpaperThumbnail_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button) return;
        var path = button.Tag?.ToString();
        if (string.IsNullOrWhiteSpace(path)) return;

        // Applique immédiatement le fond d'écran au profil sélectionné (pas besoin de cliquer sur "Sauvegarder").
        if (_selected is not null)
        {
            _selected.WallpaperPath = path;
            try { _store.UpsertProfile(_selected); }
            catch (Exception ex)
            {
                FileLog.Write("wallpapers", $"Échec persistance fond d'écran pour « {_selected.Name} » : {ex.Message}");
                SetStatus(Loc.Format("Status_WallpaperApplyFailedFormat", ex.Message));
                return;
            }
            _store.Audit("wallpaper.applied", JsonSerializer.Serialize(new { _selected.Id, _selected.Slug, path }));
            try { WallpaperService.SetForAllMonitors(path); }
            catch (Exception ex)
            {
                FileLog.Write("wallpapers", $"Échec application fond d'écran « {path} » : {ex.Message}");
                SetStatus(Loc.Format("Status_WallpaperSavedApplyFailedFormat", ex.Message));
                return;
            }
            SetStatus(Loc.Format("Status_WallpaperAppliedToProfileFormat", _selected.Name, Path.GetFileName(path)));
        }
        else
        {
            SetStatus(Loc.Format("Status_WallpaperSelectedNoProfileFormat", Path.GetFileName(path)));
        }
        FileLog.Write("wallpapers", $"Appliqué : {path}");

        // Met à jour la coche verte sur la miniature active
        RefreshWallpaperBadge();
    }

    /// <summary>Met à jour la coche verte sur la miniature correspondant au fond d'écran actif du profil sélectionné.</summary>
    private void RefreshWallpaperBadge()
    {
        string? active = _selected?.WallpaperPath;
        foreach (var w in AvailableWallpapers)
        {
            w.IsSelected = !string.IsNullOrWhiteSpace(active)
                && string.Equals(w.FullPath, active, StringComparison.OrdinalIgnoreCase);
        }
        RefreshDesktopPreview();
    }

    /// <summary>
    /// Retourne la position actuelle de la barre des tâches custom (Bottom/Top/Left/Right).
    /// Utilisé par TrayAgent pour positionner le menu contextuel comme les flyouts.
    /// </summary>
    public TaskbarPosition GetActiveTaskbarPosition() => _activeTaskbarSettings.Position;

    /// <summary>
    /// Retourne le rectangle du moniteur (en DIP) où se trouve la zone de notification,
    /// pour borner le menu contextuel tray (comme les flyouts de la barre).
    /// </summary>
    public Rect GetMonitorDipForTray()
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                var monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
                if (monitor != IntPtr.Zero)
                {
                    var info = new MONITORINFO { cbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<MONITORINFO>() };
                    if (GetMonitorInfo(monitor, ref info))
                    {
                        var source = PresentationSource.FromVisual(this);
                        if (source?.CompositionTarget != null)
                        {
                            var transform = source.CompositionTarget.TransformFromDevice;
                            var topLeft = transform.Transform(new System.Windows.Point(info.rcWork.left, info.rcWork.top));
                            var bottomRight = transform.Transform(new System.Windows.Point(info.rcWork.right, info.rcWork.bottom));
                            return new Rect(topLeft, bottomRight);
                        }
                    }
                }
            }
        }
        catch { }
        // Fallback : écran principal
        return SystemParameters.WorkArea;
    }

    // Win32 pour GetMonitorDipForTray
    private const int MONITOR_DEFAULTTONEAREST = 2;

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, int dwFlags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int left, top, right, bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO { public uint cbSize; public RECT rcMonitor; public RECT rcWork; public uint dwFlags; }

    // ======== NOUVEAUX ICONES DE BAS DE LA SIDEBAR ========

    private void StateIcon_Click(object sender, RoutedEventArgs e)
    {
        ToggleStatePanel();
    }

    private void SettingsIcon_Click(object sender, RoutedEventArgs e)
    {
        ToggleSettingsPanel();
    }

    public void ToggleStatePanel()
    {
        if (_isStateOpen)
            CloseStatePanel();
        else
            OpenStatePanel();
    }

    public void OpenStatePanel()
    {
        if (_isStateOpen) return;
        if (_isSettingsOpen) CloseSettingsPanel();
        if (_isProfileOpen) CloseProfilePanel();
        _isStateOpen = true;

        RefreshStateOverlay();
        AnimateOverlayOpen(StateOverlayContainer, StateSlideTransform);
    }

    public void CloseStatePanel()
    {
        if (!_isStateOpen) return;
        _isStateOpen = false;
        AnimateOverlayClose(StateOverlayContainer, StateSlideTransform, () => !_isStateOpen);
    }

    public void OpenProfilePanel(bool isCreationMode)
    {
        if (_isSettingsOpen) CloseSettingsPanel();
        if (_isStateOpen) CloseStatePanel();

        string initialName = isCreationMode
            ? GenerateDefaultNewProfileName()
            : (_selected?.Name ?? "");
        bool canDelete = !isCreationMode && _store.ListProfiles().Count > 1;
        ProfileOverlay.Load(initialName, isCreationMode, canDelete);

        if (!_isProfileOpen)
        {
            _isProfileOpen = true;
            AnimateOverlayOpen(ProfileOverlayContainer, ProfileSlideTransform);
        }
    }

    public void CloseProfilePanel()
    {
        if (!_isProfileOpen) return;
        _isProfileOpen = false;
        AnimateOverlayClose(ProfileOverlayContainer, ProfileSlideTransform, () => !_isProfileOpen);
    }

    public void ToggleSettingsPanel()
    {
        if (_isSettingsOpen)
            CloseSettingsPanel();
        else
            OpenSettingsPanel();
    }

    public void OpenSettingsPanel()
    {
        if (_isSettingsOpen) return;
        if (_isStateOpen) CloseStatePanel();
        if (_isProfileOpen) CloseProfilePanel();
        _isSettingsOpen = true;

        SyncSettingsOverlay();
        AnimateOverlayOpen(SettingsOverlayContainer, SettingsSlideTransform);
    }

    public void CloseSettingsPanel()
    {
        if (!_isSettingsOpen) return;
        _isSettingsOpen = false;
        AnimateOverlayClose(SettingsOverlayContainer, SettingsSlideTransform, () => !_isSettingsOpen);
    }

    private void AnimateOverlayOpen(FrameworkElement container, System.Windows.Media.TranslateTransform transform)
    {
        container.Visibility = Visibility.Visible;
        double width = MainContentHost.ActualWidth > 0
            ? MainContentHost.ActualWidth
            : Math.Max(400, ActualWidth - 280);

        transform.X = -width;
        var animation = new System.Windows.Media.Animation.DoubleAnimation
        {
            From = -width,
            To = 0,
            Duration = TimeSpan.FromMilliseconds(280),
            EasingFunction = new System.Windows.Media.Animation.CubicEase
            {
                EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut
            }
        };
        transform.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty, animation);
    }

    private void AnimateOverlayClose(FrameworkElement container, System.Windows.Media.TranslateTransform transform, Func<bool> stillClosed)
    {
        double width = MainContentHost.ActualWidth > 0
            ? MainContentHost.ActualWidth
            : Math.Max(400, ActualWidth - 280);

        var animation = new System.Windows.Media.Animation.DoubleAnimation
        {
            From = transform.X,
            To = -width,
            Duration = TimeSpan.FromMilliseconds(220),
            EasingFunction = new System.Windows.Media.Animation.CubicEase
            {
                EasingMode = System.Windows.Media.Animation.EasingMode.EaseIn
            }
        };
        animation.Completed += (_, _) =>
        {
            if (stillClosed())
            {
                container.Visibility = Visibility.Collapsed;
                transform.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty, null);
                transform.X = 0;
            }
        };
        transform.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty, animation);
    }

    private void RefreshStateOverlay()
    {
        var profiles = _store.ListProfiles();
        var activeId = ActiveProfileId();
        string? activeName = activeId is not null
            ? profiles.FirstOrDefault(p => p.Id == activeId)?.Name
            : null;

        var vdStatus = _virtualDesktops.GetStatus();
        var icStatus = _icons.GetStatus();
        string? folder = _folders.GetCurrentDesktopFolder();
        string folderDetail = (folder ?? Loc.Get("Common_Unreadable")) +
            (_folders.IsOneDriveManaged() ? Loc.Get("Feature_OneDriveSuffix") : "");

        string taskbarState = _activeTaskbarSettings.Enabled ? "active" : "inactive";
        string uiDetail = $"Barre des tâches : {taskbarState}";

        var proc = System.Diagnostics.Process.GetCurrentProcess();
        double memoryMb = proc.WorkingSet64 / (1024.0 * 1024.0);
        TimeSpan uptime = DateTime.Now - proc.StartTime;
        string uptimeText = uptime.TotalHours >= 1
            ? $"{(int)uptime.TotalHours}h {uptime.Minutes:D2}m {uptime.Seconds:D2}s"
            : $"{uptime.Minutes:D2}m {uptime.Seconds:D2}s";

        var recentLines = FileLog.ReadRecentLines(200);
        string logFile = Path.Combine(DeskPaths.LogsDir, $"desksphere-{DateTime.Now:yyyyMMdd}.log");
        double logSizeKb = File.Exists(logFile) ? new FileInfo(logFile).Length / 1024.0 : 0.0;

        var snapshot = new AppStateSnapshot(
            TotalProfiles: profiles.Count,
            ActiveProfileName: activeName,
            VirtualDesktopState: vdStatus.State.ToString(),
            WindowsBuild: _virtualDesktops.Build.ToString(),
            MemoryMb: memoryMb,
            UptimeText: uptimeText,
            ShownLogLines: recentLines.Length,
            LogFileSizeKb: logSizeKb,
            VirtualDesktopDetail: $"{vdStatus.State} — {vdStatus.Detail}",
            IconsDetail: $"{icStatus.State} — {icStatus.Detail}",
            DesktopFolderDetail: folderDetail,
            UiIntegrationsDetail: uiDetail,
            RecentLogsText: string.Join(Environment.NewLine, recentLines));

        StateOverlay.UpdateMetrics(snapshot);
    }

    private void SyncSettingsOverlay()
    {
        string accent = _store.GetMeta("ui.accent") ?? App.Options?.Ui.Accent ?? "#6366F1";
        SettingsOverlay.SyncState(_currentTheme, accent, _currentBundle, Loc.Current);
    }

    // ---------- Exposés publics pour le SlideOverPanel ----------

    public void ApplyThemePublic(string mode)
    {
        _currentTheme = mode;
        ApplyTheme(mode);
        _store.SetMeta("ui.theme", mode);
    }

    public void ApplyAccentColorPublic(string hex)
    {
        ApplyAccentColor(hex);
        _store.SetMeta("ui.accent", hex);
    }

    public void ApplyBundlePublic(string tag)
    {
        _currentBundle = tag;
        ApplyBundle(tag);
        _store.SetMeta("ui.bundle", tag);
        _store.SetMeta("ui.theme", _currentTheme);
        if (Bundles.TryGetValue(tag, out var selectedBundle))
            _store.SetMeta("ui.accent", selectedBundle.Accent);
        _store.Audit("ui.bundle.changed", JsonSerializer.Serialize(new { bundle = tag }));
    }

    public void PopulateLanguagePanelPublic()
    {
        // Le panneau Paramètres gère désormais sa propre sélection de langue.
    }

    public void SetLanguageMeta(string code)
    {
        _store.SetMeta("ui.language", code);
    }

    public void RefreshStatePublic()
    {
        RefreshState();
    }

    public void RestoreOriginalFolderPublic()
    {
        RestoreOriginalFolder_Click(null, new RoutedEventArgs());
    }

    public void BackupPublic()
    {
        Backup_Click(null, new RoutedEventArgs());
    }

    /// <summary>Stub — état du bureau déplacé dans les modales de configuration.</summary>
    private void RefreshState() { }

    public string GetStateInfoText() => "";

    public List<string> GetFeaturesListItems() => new();

    public string GetLogBoxText() => "";
}

public class WallpaperItem : INotifyPropertyChanged
{
    private string _displayName = "";
    private string _fullPath = "";
    private bool _isSelected;
    private System.Windows.Media.Imaging.BitmapSource? _thumbnail;

    public string DisplayName
    {
        get => _displayName;
        set
        {
            if (_displayName == value) return;
            _displayName = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DisplayName)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Title)));
        }
    }

    /// <summary>Titre affiché sous la miniature : toujours limité à 25 caractères (ellipse si tronqué).</summary>
    public string Title => TruncateTitle(_displayName);

    /// <summary>Limite un titre à 25 caractères affichés (« … » inclus quand il est tronqué).</summary>
    public static string TruncateTitle(string s) =>
        string.IsNullOrEmpty(s) || s.Length <= 25 ? s : s[..24] + "…";

    public string FullPath
    {
        get => _fullPath;
        set
        {
            if (_fullPath == value) return;
            _fullPath = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(FullPath)));
        }
    }
    /// <summary>Miniature décodée à taille réduite (cache <see cref="WallpaperThumbs"/>),
    /// assignée en arrière-plan après le chargement pour ne pas bloquer l'ouverture de l'onglet.</summary>
    public System.Windows.Media.Imaging.BitmapSource? Thumbnail
    {
        get => _thumbnail;
        set
        {
            if (_thumbnail == value) return;
            _thumbnail = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Thumbnail)));
        }
    }
    /// <summary>Vrai quand ce fond d'écran est celui actuellement appliqué au profil sélectionné (affiche la coche verte).</summary>
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
        }
    }
    public event PropertyChangedEventHandler? PropertyChanged;
}
