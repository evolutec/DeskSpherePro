using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DeskSphere.App.Localization;
using DeskSphere.App.Taskbar;
using DeskSphere.Core;
using DeskSphere.Core.Taskbar;
using DeskSphere.Windows;
using Microsoft.Win32;

namespace DeskSphere.App;

/// <summary>
/// Panneau latéral droit d'édition du bureau (fond d'écran, icônes, barre des tâches).
/// Remplace les trois anciennes modales Window (WallpaperSettingsDialog, IconsSettingsDialog,
/// TaskbarSettingsDialog) par un panneau non bloquant intégré à la fenêtre principale.
/// </summary>
public partial class DesktopSettingsPanel : UserControl
{
    public enum ViewMode
    {
        Wallpaper,
        Icons,
        Taskbar,
        Notifications
    }

    public event EventHandler? CloseRequested;

    private DeskStore _store = null!;
    private DesktopProfile _profile = null!;
    private IconVisibilityService _iconVisibility = null!;
    private DesktopFolderService _folders = null!;
    private Func<string, ImageSource?> _iconExtractor = null!;
    private MainWindow _mainWindow = null!;

    private readonly ObservableCollection<IconCatalogViewModel> _iconVMs = new();
    private TaskbarSettings _taskbarSettings = null!;
    private Action<TaskbarSettings> _onSettingsChanged = null!;
    private bool _isLoading;
    private bool _initializing;
    private bool _hasPendingChanges;

    // ==================== Notifications ====================
    private NotificationSettings _notificationSettings = null!;
    private Action<NotificationSettings>? _onNotificationSettingsChanged;

    public DesktopSettingsPanel()
    {
        InitializeComponent();
    }

    /// <summary>Configure le panneau avec les dépendances du profil en cours d'édition.</summary>
    public void Configure(MainWindow mainWindow,
                          DeskStore store,
                          DesktopProfile profile,
                          IconVisibilityService iconVisibility,
                          DesktopFolderService folders,
                          Func<string, ImageSource?> iconExtractor,
                          TaskbarSettings taskbarSettings,
                          Action<TaskbarSettings> onSettingsChanged,
                          NotificationSettings? notificationSettings = null,
                          Action<NotificationSettings>? onNotificationSettingsChanged = null)
    {
        _mainWindow = mainWindow;
        _store = store;
        _profile = profile;
        _iconVisibility = iconVisibility;
        _folders = folders;
        _iconExtractor = iconExtractor;
        _taskbarSettings = taskbarSettings.Clone();
        _onSettingsChanged = onSettingsChanged;
        _notificationSettings = notificationSettings ?? NotificationSettings.Default();
        _onNotificationSettingsChanged = onNotificationSettingsChanged;

        _hasPendingChanges = false;
        UpdateTaskbarPositionButtonVisuals();

        SetView(_currentView);
    }

    private ViewMode _currentView = ViewMode.Wallpaper;

    public void SetView(ViewMode mode)
    {
        _currentView = mode;
        WallpaperView.Visibility = mode == ViewMode.Wallpaper ? Visibility.Visible : Visibility.Collapsed;
        IconsView.Visibility = mode == ViewMode.Icons ? Visibility.Visible : Visibility.Collapsed;
        TaskbarView.Visibility = mode == ViewMode.Taskbar ? Visibility.Visible : Visibility.Collapsed;
        NotificationsView.Visibility = mode == ViewMode.Notifications ? Visibility.Visible : Visibility.Collapsed;

        PanelTitle.Text = mode switch
        {
            ViewMode.Wallpaper => Loc.Get("Wallpaper_AvailableHeading"),
            ViewMode.Icons => Loc.Get("Tab_Icons"),
            ViewMode.Taskbar => Loc.Get("Taskbar_SettingsIntro"),
            ViewMode.Notifications => Loc.Get("Notifications_Heading"),
            _ => Loc.Get("Wallpaper_AvailableHeading")
        };
        PanelSubtitle.Text = mode switch
        {
            ViewMode.Wallpaper => Loc.Get("Wallpaper_CatalogHint"),
            ViewMode.Icons => Loc.Get("Icons_Intro"),
            ViewMode.Taskbar => Loc.Get("Taskbar_SettingsIntro"),
            ViewMode.Notifications => Loc.Get("Notifications_Intro"),
            _ => ""
        };

        switch (mode)
        {
            case ViewMode.Wallpaper:
                RefreshWallpaperCatalog();
                break;
            case ViewMode.Icons:
                LoadIconCatalog();
                break;
            case ViewMode.Taskbar:
                InitTaskbarUI();
                break;
            case ViewMode.Notifications:
                InitNotificationsUI();
                break;
        }
    }

    /// <summary>
    /// Fais suivre au panneau les réglages réellement appliqués (changement de
    /// profil ou de bureau virtuel pendant l'ouverture). Si l'objet diffère de
    /// celui affiché, le panneau est reconfiguré ; sinon seule la position est
    /// rafraîchie (évite de reconstruire la liste des épinglages à chaque
    /// modification faite dans le panneau lui-même).
    /// </summary>
    public void SyncTaskbarSettings(TaskbarSettings settings)
    {
        if (settings is null) return;

        if (!ReferenceEquals(_taskbarSettings, settings))
        {
            _taskbarSettings = settings;
            InitTaskbarUI();
            return;
        }

        _initializing = true;
        try
        {
            UpdateTaskbarPositionButtonVisuals();
        }
        finally
        {
            _initializing = false;
        }
    }

    // ==================== Fond d'écran ====================

    private void RefreshWallpaperCatalog()
    {
        if (_isLoading) return;
        _isLoading = true;

        try
        {
            // Sécurité : si le catalogue est vide (ex. premier lancement / rechargement), le recharger.
            if (_mainWindow.AvailableWallpapers.Count == 0)
                _mainWindow.ReloadAvailableWallpapers();

            string? currentPath = _profile.WallpaperPath;
            foreach (var wp in _mainWindow.AvailableWallpapers)
            {
                wp.IsSelected = string.Equals(wp.FullPath, currentPath, StringComparison.OrdinalIgnoreCase);
            }

            WallpaperCatalog.ItemsSource = null;
            WallpaperCatalog.ItemsSource = _mainWindow.AvailableWallpapers;

            // Précharge les miniatures (décodage en arrière-plan) dès l'ouverture du catalogue.
            foreach (var wp in _mainWindow.AvailableWallpapers)
                _mainWindow.PreloadWallpaperThumbnailPublic(wp);
        }
        finally
        {
            _isLoading = false;
        }
    }

    private void AddWallpaper_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = Loc.Get("Tooltip_AddWallpaper"),
            Filter = "Images|*.jpg;*.jpeg;*.png;*.bmp;*.webp|Tous les fichiers|*.*",
            Multiselect = true
        };

        if (dlg.ShowDialog(_mainWindow) == true)
        {
            foreach (string file in dlg.FileNames)
            {
                try
                {
                    _mainWindow.AddWallpaperFile(file);
                }
                catch { /* ignored */ }
            }
            RefreshWallpaperCatalog();
        }
    }

    private void BrowseWallpaper_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = Loc.Get("Wallpaper_Browse"),
            Filter = "Images|*.jpg;*.jpeg;*.png;*.bmp;*.webp|Tous les fichiers|*.*"
        };

        if (dlg.ShowDialog(_mainWindow) == true)
        {
            WallpaperPathBox.Text = dlg.FileName;
            ApplyWallpaperPath(dlg.FileName);
        }
    }

    private void WallpaperThumbnail_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string path)
        {
            ApplyWallpaperPath(path);
            RefreshWallpaperCatalog();
        }
    }

    private void ApplyWallpaperPath(string path)
    {
        _profile.WallpaperPath = path;
        _mainWindow.RefreshDesktopPreview();
        MarkPending();
    }

    private void WallpaperOptions_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is WallpaperItem item)
        {
            var cm = new ContextMenu();
            var deleteItem = new MenuItem
            {
                Header = Loc.Get("Wallpaper_Delete"),
                Tag = item
            };
            deleteItem.Click += DeleteWallpaper_Click;
            cm.Items.Add(deleteItem);
            cm.PlacementTarget = btn;
            cm.IsOpen = true;
            e.Handled = true;
        }
    }

    private void DeleteWallpaper_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem mi && mi.Tag is WallpaperItem item)
        {
            var result = MessageBox.Show(
                $"{Loc.Get("Wallpaper_ConfirmDelete")} \"{item.Title}\"?",
                Loc.Get("Common_Confirm"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (result == MessageBoxResult.Yes)
            {
                try
                {
                    _mainWindow.DeleteWallpaperFile(item.FullPath);
                    if (string.Equals(_profile.WallpaperPath, item.FullPath, StringComparison.OrdinalIgnoreCase))
                    {
                        _profile.WallpaperPath = null;
                        _mainWindow.RefreshDesktopPreview();
                        MarkPending();
                    }
                    RefreshWallpaperCatalog();
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"{Loc.Get("Common_Error")}: {ex.Message}",
                                    Loc.Get("Common_Error"),
                                    MessageBoxButton.OK,
                                    MessageBoxImage.Error);
                }
            }
        }
    }

    public bool HasPendingChanges => _hasPendingChanges;

    /// <summary>Applique les modifications en attente au profil et les persiste en base de données.</summary>
    public void ApplyPendingChanges()
    {
        ApplyChanges();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    private void MarkPending()
    {
        _hasPendingChanges = true;
    }

    /// <summary>Applique les modifications en attente au profil et les persiste en base de données.</summary>
    private void ApplyChanges()
    {
        // Persister tout (profil/fond d'écran, visibilité icônes, barre des tâches JSON, notifications JSON).
        SaveAllSettings();

        // Appliquer le fond d'écran au bureau réel (tous les moniteurs).
        if (!string.IsNullOrWhiteSpace(_profile.WallpaperPath))
            WallpaperService.SetForAllMonitors(_profile.WallpaperPath);

        // Appliquer la barre des tâches en direct (fenêtres AppBar, résolution de collision).
        _onSettingsChanged?.Invoke(_taskbarSettings);

        // Rafraîchir l'aperçu.
        _mainWindow.RefreshDesktopPreview();

        _hasPendingChanges = false;
    }

    // ==================== Icônes ====================

    private async void LoadIconCatalog()
    {
        if (_isLoading) return;
        _isLoading = true;

        try
        {
            IconCatalogList.ItemsSource = null;
            _iconVMs.Clear();
            IconCatalogStatus.Text = Loc.Get("Icons_Scanning");

            await Task.Run(() => _iconVisibility.ScanCatalog(_store, _profile.Id));

            var visibility = _store.GetIconVisibilityMap(_profile.Id);

            var userDirs = new List<string?>
            {
                _folders.GetCurrentDesktopFolder(),
                _iconVisibility.StashDirForSlug(_profile.Slug),
                _store.GetMeta("desktopFolder.beforeFirstSwitch"),
            };
            foreach (var p in _store.ListProfiles(includeDeleted: true))
            {
                userDirs.Add(string.IsNullOrWhiteSpace(p.DesktopFolderPath)
                    ? DeskPaths.DesktopFolderForSlug(p.Slug)
                    : p.DesktopFolderPath);
                userDirs.Add(_iconVisibility.StashDirForSlug(p.Slug));
            }
            string publicDir = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);

            foreach (var item in _store.ListCatalogItems())
            {
                bool visible = item.Kind == DesktopItemKind.Public
                    || !visibility.TryGetValue(item.ItemKey, out bool v) || v;
                string? path = ResolveItemPath(item, item.Kind == DesktopItemKind.Public
                    ? new List<string?> { publicDir }
                    : userDirs);
                if (path is null) continue;
                var vm = new IconCatalogViewModel(item, visible,
                    path is null ? null : _iconExtractor(path), path is not null);
                vm.PropertyChanged += IconVm_PropertyChanged;
                _iconVMs.Add(vm);
            }

            IconCatalogList.ItemsSource = _iconVMs;
            IconCatalogStatus.Text = _iconVMs.Count == 0
                ? Loc.Get("Icons_CatalogEmpty")
                : Loc.Format("Icons_KnownForFormat", _iconVMs.Count, _profile.Name);
        }
        catch (Exception ex)
        {
            IconCatalogStatus.Text = $"Erreur : {ex.Message}";
        }
        finally
        {
            _isLoading = false;
        }
    }

    private async void ScanIconsCatalog_Click(object sender, RoutedEventArgs e)
    {
        if (_isLoading) return;
        _isLoading = true;

        try
        {
            IconCatalogStatus.Text = Loc.Get("Icons_Scanning");
            IconCatalogList.ItemsSource = null;
            _iconVMs.Clear();

            await Task.Run(() => _iconVisibility.ScanCatalog(_store, _profile.Id));

            var visibility = _store.GetIconVisibilityMap(_profile.Id);

            var userDirs = new List<string?>
            {
                _folders.GetCurrentDesktopFolder(),
                _iconVisibility.StashDirForSlug(_profile.Slug),
                _store.GetMeta("desktopFolder.beforeFirstSwitch"),
            };
            foreach (var p in _store.ListProfiles(includeDeleted: true))
            {
                userDirs.Add(string.IsNullOrWhiteSpace(p.DesktopFolderPath)
                    ? DeskPaths.DesktopFolderForSlug(p.Slug)
                    : p.DesktopFolderPath);
                userDirs.Add(_iconVisibility.StashDirForSlug(p.Slug));
            }
            string publicDir = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);

            foreach (var item in _store.ListCatalogItems())
            {
                bool visible = item.Kind == DesktopItemKind.Public
                    || !visibility.TryGetValue(item.ItemKey, out bool v) || v;
                string? path = ResolveItemPath(item, item.Kind == DesktopItemKind.Public
                    ? new List<string?> { publicDir }
                    : userDirs);
                if (path is null) continue;
                var vm = new IconCatalogViewModel(item, visible,
                    path is null ? null : _iconExtractor(path), path is not null);
                vm.PropertyChanged += IconVm_PropertyChanged;
                _iconVMs.Add(vm);
            }

            IconCatalogList.ItemsSource = _iconVMs;
            IconCatalogStatus.Text = _iconVMs.Count == 0
                ? Loc.Get("Icons_CatalogEmpty")
                : Loc.Format("Icons_KnownForFormat", _iconVMs.Count, _profile.Name);

            // Sauvegarde différée : effectuée à la fermeture du panneau (SaveAllSettings).
        }
        catch (Exception ex)
        {
            IconCatalogStatus.Text = $"Erreur : {ex.Message}";
        }
        finally
        {
            _isLoading = false;
        }
    }

    private static string? ResolveItemPath(DesktopCatalogItem item, IEnumerable<string?> dirs)
    {
        foreach (string? dir in dirs)
        {
            if (string.IsNullOrWhiteSpace(dir)) continue;
            string candidate = Path.Combine(dir, item.FileName);
            if (File.Exists(candidate) || Directory.Exists(candidate)) return candidate;
        }
        return null;
    }

    private void SaveIconVisibility()
    {
        var toSave = _iconVMs
            .Where(vm => vm.Visible)
            .Select(vm => new IconLayoutItem(
                vm.DisplayName,
                "monitor:primary",
                96,
                0,
                0))
            .ToList();

        _store.SaveVisibleIconLayout(_profile.Id, toSave);
    }

    private void IconVm_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_initializing) return;
        if (e.PropertyName == nameof(IconCatalogViewModel.Visible) && sender is IconCatalogViewModel vm)
        {
            // Rafraîchir l'aperçu seulement. La persistance et l'application en direct
            // sont différées au clic sur Appliquer.
            _mainWindow.RefreshDesktopPreview();
            MarkPending();
        }
    }

    // ==================== Notifications ====================

    private void InitNotificationsUI()
    {
        _initializing = true;
        try
        {
            NotificationsEnabledCheck.IsChecked = _notificationSettings.Enabled;
            NotificationsSoundCheck.IsChecked = _notificationSettings.Sound;
            NotificationsBannersCheck.IsChecked = _notificationSettings.Banners;

            NotificationsPositionCombo.SelectedIndex = (int)_notificationSettings.Position;
            NotificationsMaxCountCombo.SelectedIndex = _notificationSettings.MaxSimultaneous switch
            {
                3 => 0, 5 => 1, 10 => 2, _ => 3
            };
            NotificationsDurationCombo.SelectedIndex = _notificationSettings.DurationSeconds switch
            {
                5 => 0, 10 => 1, 15 => 2, 30 => 3, _ => 4
            };
            NotificationsOpacityCombo.SelectedIndex = _notificationSettings.OpacityPercent switch
            {
                70 => 0, 85 => 1, _ => 2
            };
            NotificationsAnimationCombo.SelectedIndex = (int)_notificationSettings.Animation;
        }
        finally
        {
            _initializing = false;
        }
    }

    private void NotificationsEnabledCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        _notificationSettings.Enabled = NotificationsEnabledCheck.IsChecked == true;
        _onNotificationSettingsChanged?.Invoke(_notificationSettings);
        _mainWindow.RefreshDesktopPreview();
        MarkPending();
    }

    private void NotificationsSoundCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        _notificationSettings.Sound = NotificationsSoundCheck.IsChecked == true;
        _onNotificationSettingsChanged?.Invoke(_notificationSettings);
        _mainWindow.RefreshDesktopPreview();
        MarkPending();
    }

    private void NotificationsBannersCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        _notificationSettings.Banners = NotificationsBannersCheck.IsChecked == true;
        _onNotificationSettingsChanged?.Invoke(_notificationSettings);
        _mainWindow.RefreshDesktopPreview();
        MarkPending();
    }

    private void NotificationsPositionCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing || NotificationsPositionCombo.SelectedItem is not ComboBoxItem) return;
        _notificationSettings.Position = (NotificationPosition)NotificationsPositionCombo.SelectedIndex;
        _onNotificationSettingsChanged?.Invoke(_notificationSettings);
        _mainWindow.RefreshDesktopPreview();
        MarkPending();
    }

    private void NotificationsMaxCountCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing || NotificationsMaxCountCombo.SelectedItem is not ComboBoxItem) return;
        _notificationSettings.MaxSimultaneous = NotificationsMaxCountCombo.SelectedIndex switch
        {
            0 => 3, 1 => 5, 2 => 10, _ => 20
        };
        _onNotificationSettingsChanged?.Invoke(_notificationSettings);
        _mainWindow.RefreshDesktopPreview();
        MarkPending();
    }

    private void NotificationsDurationCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing || NotificationsDurationCombo.SelectedItem is not ComboBoxItem) return;
        _notificationSettings.DurationSeconds = NotificationsDurationCombo.SelectedIndex switch
        {
            0 => 5, 1 => 10, 2 => 15, 3 => 30, _ => 60
        };
        _onNotificationSettingsChanged?.Invoke(_notificationSettings);
        _mainWindow.RefreshDesktopPreview();
        MarkPending();
    }

    private void NotificationsOpacityCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing || NotificationsOpacityCombo.SelectedItem is not ComboBoxItem) return;
        _notificationSettings.OpacityPercent = NotificationsOpacityCombo.SelectedIndex switch
        {
            0 => 70, 1 => 85, _ => 100
        };
        _onNotificationSettingsChanged?.Invoke(_notificationSettings);
        _mainWindow.RefreshDesktopPreview();
        MarkPending();
    }

    private void NotificationsAnimationCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing || NotificationsAnimationCombo.SelectedItem is not ComboBoxItem) return;
        _notificationSettings.Animation = (NotificationAnimation)NotificationsAnimationCombo.SelectedIndex;
        _onNotificationSettingsChanged?.Invoke(_notificationSettings);
        _mainWindow.RefreshDesktopPreview();
        MarkPending();
    }

    /// <summary>Visibilité des icônes en attente (vue Icons uniquement), reflétant les VM du catalogue.
    /// Clé = SnapshotName (clé des layouts, identique à PreviewIconEntry.Name).
    /// Null lorsque le panneau n'est pas en vue Icons.</summary>
    public IReadOnlyDictionary<string, bool>? PendingIconVisibility
    {
        get
        {
            if (_currentView != ViewMode.Icons) return null;
            var dict = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            foreach (var vm in _iconVMs)
                dict[vm.SnapshotName] = vm.Visible;
            return dict;
        }
    }

    /// <summary>Réglages de la barre en cours d'édition (clone), utilisés pour l'aperçu en direct.
    /// Retourne le clone créé à l'ouverture du panneau ; null avant Configure().</summary>
    public TaskbarSettings? PendingTaskbarSettings => _taskbarSettings;

    /// <summary>Sauvegarde persistante de toutes les modifications effectuées dans le panneau.
    /// Appelée à la fermeture du panneau (MainWindow.CloseDesktopSettingsPanel) et au clic sur Appliquer.</summary>
    public void SaveAllSettings()
    {
        // Fond d'écran : sauvegarde le profil (inclut WallpaperPath).
        _mainWindow.SaveProfile(_profile);

        // Icônes : persister la visibilité de toutes les icônes du catalogue (en attente d'Appliquer).
        foreach (var vm in _iconVMs)
            _store.SetIconVisibility(_profile.Id, vm.ItemKey, vm.Visible);

        // Barre des tâches : persistance JSON.
        TaskbarSettingsStore.Save(_taskbarSettings);

        // Notifications : persistance JSON.
        NotificationSettingsStore.Save(_notificationSettings);

        _hasPendingChanges = false;
    }

    // ==================== Barre des tâches ====================

    private void InitTaskbarUI()
    {
        FileLog.Write("taskbar", $"Panel taskbar init pos={_taskbarSettings.Position} showAll={_taskbarSettings.ShowOnAllMonitors} thickness={_taskbarSettings.ThicknessDip}");
        _initializing = true;
        try
        {
            TaskbarEnabledCheck.IsChecked = _taskbarSettings.Enabled;
            TaskbarAutoHideCheck.IsChecked = _taskbarSettings.AutoHide;
            TaskbarShapeCombo.SelectedIndex = (int)_taskbarSettings.Shape;
            TaskbarOpacityCombo.SelectedIndex = NearestOpacityIndex(_taskbarSettings.OpacityPercent);
            TaskbarAlignmentCombo.SelectedIndex = (int)_taskbarSettings.Alignment;
            TaskbarShowOnAllMonitorsCheck.IsChecked = _taskbarSettings.ShowOnAllMonitors;
            TaskbarShowWindowsButtonCheck.IsChecked = _taskbarSettings.ShowWindowsButton;
            TaskbarShowTaskViewCheck.IsChecked = _taskbarSettings.ShowTaskViewButton;
            TaskbarLengthSlider.Value = _taskbarSettings.LengthPercent;
            TaskbarLengthValue.Text = $"{_taskbarSettings.LengthPercent} %";
            TaskbarNativeCombo.SelectedIndex = (int)_taskbarSettings.NativeTaskbar;
            BuildTaskbarColorButtons();
            RefreshTaskbarPinnedList();

            if (TaskbarIconSpacingSlider is not null)
                TaskbarIconSpacingSlider.Value = _taskbarSettings.IconSpacingDip;
            TaskbarIconSpacingValue.Text = $"{_taskbarSettings.IconSpacingDip:0} DIP";
            UpdateTaskbarPositionButtonVisuals();
            UpdateTaskbarThicknessButtonVisuals();
        }
        finally
        {
            _initializing = false;
        }
    }

    private void BuildTaskbarColorButtons()
    {
        TaskbarColorPanel.Children.Clear();
        foreach (var hex in TaskbarColorChoices)
        {
            var btn = new Button
            {
                Tag = hex,
                Background = (Brush?)new BrushConverter().ConvertFromString(hex),
                Style = TryFindResource("Ds.AccentButton") as Style,
                ToolTip = hex,
                Width = 24,
                Height = 24,
                Margin = new Thickness(0, 0, 6, 6),
                Padding = new Thickness(0)
            };
            btn.Click += TaskbarColorButton_Click;
            TaskbarColorPanel.Children.Add(btn);
        }
        UpdateTaskbarColorSelection();
    }

    private void TaskbarColorButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string hex) return;
        _taskbarSettings.ColorHex = hex;
        UpdateTaskbarColorSelection();
        _mainWindow.RefreshDesktopPreview();
        MarkPending();
    }

    private void UpdateTaskbarColorSelection()
    {
        var activeHex = _taskbarSettings.ColorHex;
        foreach (var child in TaskbarColorPanel.Children)
        {
            if (child is not Button btn) continue;
            bool isActive = string.Equals(btn.Tag as string, activeHex, StringComparison.OrdinalIgnoreCase);
            btn.BorderBrush = isActive ? (TryFindResource("DsForeground") as Brush ?? Brushes.White) : Brushes.Transparent;
            btn.BorderThickness = isActive ? new Thickness(2) : new Thickness(0);
        }
    }

    private void RefreshTaskbarPinnedList()
    {
        TaskbarPinnedPanel.Children.Clear();

        foreach (var app in _taskbarSettings.PinnedApps)
        {
            var border = new Border
            {
                Style = TryFindResource("Ds.Card") as Style,
                Margin = new Thickness(0, 0, 0, 8),
                Padding = new Thickness(12, 8, 12, 8)
            };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var imgSource = _iconExtractor(app.EffectiveTargetPath);
            if (imgSource is not null)
            {
                grid.Children.Add(new Image
                {
                    Source = imgSource,
                    Width = 24,
                    Height = 24,
                    Margin = new Thickness(0, 0, 10, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Stretch = Stretch.Uniform
                });
            }
            else
            {
                grid.Children.Add(new Border
                {
                    Width = 24,
                    Height = 24,
                    CornerRadius = new CornerRadius(4),
                    Background = new SolidColorBrush(Color.FromArgb(120, 255, 255, 255)),
                    Margin = new Thickness(0, 0, 10, 0),
                    VerticalAlignment = VerticalAlignment.Center
                });
            }

            var nameText = new TextBlock
            {
                Text = app.DisplayName,
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 13,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(nameText, 1);
            grid.Children.Add(nameText);

            var removeBtn = new Button
            {
                Content = "✕",
                FontSize = 11,
                Padding = new Thickness(6, 2, 6, 2),
                Style = TryFindResource("Ds.Button.Ghost") as Style,
                ToolTip = Loc.Get("Taskbar_RemovePinned"),
                Tag = app
            };
            removeBtn.Click += RemovePinned_Click;
            Grid.SetColumn(removeBtn, 2);
            grid.Children.Add(removeBtn);

            border.Child = grid;
            TaskbarPinnedPanel.Children.Add(border);
        }

        TaskbarPinnedStatus.Text = $"{_taskbarSettings.PinnedApps.Count} application(s) épinglée(s)";
    }

    private void RemovePinned_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is PinnedTaskbarApp app)
        {
            _taskbarSettings.PinnedApps.Remove(app);
            RefreshTaskbarPinnedList();
            _mainWindow.RefreshDesktopPreview();
        MarkPending();
        }
    }

    private void TaskbarEnabledCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        _taskbarSettings.Enabled = TaskbarEnabledCheck.IsChecked == true;
        _mainWindow.RefreshDesktopPreview();
        MarkPending();
    }

    private void TaskbarAutoHideCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        _taskbarSettings.AutoHide = TaskbarAutoHideCheck.IsChecked == true;
        _mainWindow.RefreshDesktopPreview();
        MarkPending();
    }

    private void TaskbarPositionButton_Click(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        if (sender is not Button btn) return;
        var pos = btn.Name switch
        {
            "TaskbarPositionBottomButton" => TaskbarPosition.Bottom,
            "TaskbarPositionTopButton" => TaskbarPosition.Top,
            "TaskbarPositionLeftButton" => TaskbarPosition.Left,
            "TaskbarPositionRightButton" => TaskbarPosition.Right,
            _ => TaskbarPosition.Bottom
        };
        if (_taskbarSettings.Position == pos) return;
        _taskbarSettings.Position = pos;
        UpdateTaskbarPositionButtonVisuals();
        _mainWindow.RefreshDesktopPreview();
        MarkPending();
    }

    private void UpdateTaskbarPositionButtonVisuals()
    {
        var selected = _taskbarSettings.Position;
        void Set(Button btn, TaskbarPosition p)
        {
            bool isSelected = p == selected;
            if (btn.Content is Border outer && outer.Child is Border inner)
            {
                var accent = (Brush?)this.TryFindResource("DsAccent") ?? Brushes.Gray;
                var muted = (Brush?)this.TryFindResource("DsMuted") ?? Brushes.Gray;
                var surface = (Brush?)this.TryFindResource("DsSurface") ?? Brushes.Transparent;
                outer.BorderBrush = isSelected ? accent : muted;
                inner.BorderBrush = outer.BorderBrush;
                outer.BorderThickness = isSelected ? new Thickness(2) : new Thickness(1);
                outer.Background = isSelected ? surface : Brushes.Transparent;
            }
        }
        Set(TaskbarPositionBottomButton, TaskbarPosition.Bottom);
        Set(TaskbarPositionTopButton, TaskbarPosition.Top);
        Set(TaskbarPositionLeftButton, TaskbarPosition.Left);
        Set(TaskbarPositionRightButton, TaskbarPosition.Right);
    }

    private void TaskbarShapeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing || TaskbarShapeCombo.SelectedItem is not ComboBoxItem) return;
        _taskbarSettings.Shape = (TaskbarShape)TaskbarShapeCombo.SelectedIndex;
        _mainWindow.RefreshDesktopPreview();
        MarkPending();
    }

    private void TaskbarThicknessButton_Click(object sender, RoutedEventArgs e)
    {
        if (_initializing || sender is not Button btn) return;
        if (!double.TryParse(btn.Tag as string, System.Globalization.NumberStyles.Any,
                          System.Globalization.CultureInfo.InvariantCulture, out var val)) return;
        _taskbarSettings.ThicknessDip = val;
        _taskbarSettings.HeightDip = 0;
        UpdateTaskbarThicknessButtonVisuals();
        _mainWindow.RefreshDesktopPreview();
        MarkPending();
    }

    private void UpdateTaskbarThicknessButtonVisuals()
    {
        double selected = _taskbarSettings.ThicknessDip;
        void Set(Button btn, double value)
        {
            bool isSelected = Math.Abs(value - selected) < 0.001;
            if (btn.Content is Border bar)
            {
                var accent = (Brush?)this.TryFindResource("DsAccent") ?? Brushes.Gray;
                var muted = (Brush?)this.TryFindResource("DsMuted") ?? Brushes.Gray;
                var surface = (Brush?)this.TryFindResource("DsSurface") ?? Brushes.Transparent;
                bar.Background = isSelected ? accent : muted;
                btn.Background = isSelected ? surface : Brushes.Transparent;
                btn.BorderBrush = isSelected ? accent : muted;
                btn.BorderThickness = isSelected ? new Thickness(1.5) : new Thickness(1);
            }
        }
        Set(TaskbarThickness36Button, 36);
        Set(TaskbarThickness44Button, 44);
        Set(TaskbarThickness56Button, 56);
        Set(TaskbarThickness72Button, 72);
        Set(TaskbarThickness88Button, 88);
        Set(TaskbarThickness104Button, 104);
    }

    private void TaskbarLengthSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_initializing || _taskbarSettings is null || TaskbarLengthSlider is null) return;
        var pct = (int)Math.Round(TaskbarLengthSlider.Value);
        _taskbarSettings.LengthPercent = pct;
        TaskbarLengthValue.Text = $"{pct} %";
        _mainWindow.RefreshDesktopPreview();
        MarkPending();
    }

    private void TaskbarOpacityCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing || TaskbarOpacityCombo.SelectedItem is not ComboBoxItem item) return;
        if (item.Content is string content && content.EndsWith(" %", StringComparison.Ordinal) &&
            int.TryParse(content[..^2], out var pct))
        {
            _taskbarSettings.OpacityPercent = pct;
            _mainWindow.RefreshDesktopPreview();
        MarkPending();
        }
    }

    private void TaskbarAlignmentCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing || TaskbarAlignmentCombo.SelectedItem is not ComboBoxItem) return;
        _taskbarSettings.Alignment = (TaskbarAlignment)TaskbarAlignmentCombo.SelectedIndex;
        _mainWindow.RefreshDesktopPreview();
        MarkPending();
    }

    private void TaskbarIconSpacingSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_initializing) return;
        _taskbarSettings.IconSpacingDip = (int)Math.Round(e.NewValue);
        TaskbarIconSpacingValue.Text = $"{_taskbarSettings.IconSpacingDip:0} DIP";
        _mainWindow.RefreshDesktopPreview();
        MarkPending();
    }

    private void TaskbarShowOnAllMonitorsCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        _taskbarSettings.ShowOnAllMonitors = TaskbarShowOnAllMonitorsCheck.IsChecked == true;
        _mainWindow.RefreshDesktopPreview();
        MarkPending();
    }

    private void TaskbarShowWindowsButtonCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        _taskbarSettings.ShowWindowsButton = TaskbarShowWindowsButtonCheck.IsChecked == true;
        _mainWindow.RefreshDesktopPreview();
        MarkPending();
    }

    private void TaskbarShowTaskViewCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        _taskbarSettings.ShowTaskViewButton = TaskbarShowTaskViewCheck.IsChecked == true;
        _mainWindow.RefreshDesktopPreview();
        MarkPending();
    }

    private void TaskbarNativeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing || TaskbarNativeCombo.SelectedItem is not ComboBoxItem) return;
        _taskbarSettings.NativeTaskbar = (NativeTaskbarVisibility)TaskbarNativeCombo.SelectedIndex;
        _mainWindow.RefreshDesktopPreview();
        MarkPending();
    }

    private void AddTaskbarPinned_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = Loc.Get("Taskbar_AddPinned"),
            Filter = "Applications|*.exe;*.lnk|Tous les fichiers|*.*",
            Multiselect = true
        };

        if (dlg.ShowDialog(_mainWindow) != true) return;

        bool added = false;
        foreach (string file in dlg.FileNames)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(file)) continue;

                string extension = System.IO.Path.GetExtension(file);
                string displayName;
                string? targetPath = null;

                if (string.Equals(extension, ".lnk", StringComparison.OrdinalIgnoreCase))
                {
                    // Raccourci : on résout la cible pour l'icône et le rapprochement fenêtre.
                    if (ShortcutResolver.TryResolve(file, out string target, out _, out _))
                    {
                        targetPath = target;
                        displayName = System.IO.Path.GetFileNameWithoutExtension(target);
                        if (string.IsNullOrWhiteSpace(displayName))
                            displayName = System.IO.Path.GetFileNameWithoutExtension(file);
                    }
                    else
                    {
                        displayName = System.IO.Path.GetFileNameWithoutExtension(file);
                    }
                }
                else
                {
                    displayName = System.IO.Path.GetFileNameWithoutExtension(file);
                }

                if (string.IsNullOrWhiteSpace(displayName)) continue;

                bool already = _taskbarSettings.PinnedApps.Any(p =>
                    string.Equals(RunningWindowTracker.NormalizePath(p.EffectiveTargetPath),
                                  RunningWindowTracker.NormalizePath(targetPath ?? file),
                                  StringComparison.OrdinalIgnoreCase));
                if (already) continue;

                _taskbarSettings.PinnedApps.Add(new PinnedTaskbarApp
                {
                    Path = file,
                    TargetPath = targetPath,
                    DisplayName = displayName
                });
                added = true;
            }
            catch (Exception ex)
            {
                FileLog.Write("taskbar", $"Épinglage échoué pour {file} : {ex.Message}");
            }
        }

        if (added)
        {
            RefreshTaskbarPinnedList();
            _mainWindow.RefreshDesktopPreview();
        MarkPending();
        }
    }

    // ==================== Helpers ====================

    private static int NearestOpacityIndex(int pct)
    {
        var choices = new[] { 50, 70, 85, 100 };
        return choices.Select((v, i) => new { v, i })
                      .OrderBy(x => Math.Abs(x.v - pct))
                      .First().i;
    }

    private static int NearestThicknessIndex(double dip)
    {
        var choices = new[] { 36.0, 44.0, 56.0, 72.0, 88.0, 104.0 };
        return choices.Select((v, i) => new { v, i })
                      .OrderBy(x => Math.Abs(x.v - dip))
                      .First().i;
    }

    private static int NearestLengthIndex(int pct)
    {
        var choices = new[] { 50, 65, 75, 85, 100 };
        return choices.Select((v, i) => new { v, i })
                      .OrderBy(x => Math.Abs(x.v - pct))
                      .First().i;
    }

    private static readonly string[] TaskbarColorChoices =
    {
        "#101828", "#1E1E2E", "#232733", "#1D4ED8",
        "#6D28D9", "#9333EA", "#C026D3", "#DB2777",
        "#0E7490", "#0D9488", "#14532D", "#166534",
        "#B45309", "#C2410C", "#F8FAFC", "#E2E8F0",
    };
}
