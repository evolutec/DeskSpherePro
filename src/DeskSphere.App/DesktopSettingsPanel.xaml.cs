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
        _taskbarSettings = taskbarSettings;
        _onSettingsChanged = onSettingsChanged;
        _notificationSettings = notificationSettings ?? NotificationSettings.Default();
        _onNotificationSettingsChanged = onNotificationSettingsChanged;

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
            if (TaskbarPositionCombo.SelectedIndex != (int)settings.Position)
            {
                TaskbarPositionCombo.SelectedIndex = (int)settings.Position;
                FileLog.Write("taskbar", $"Sync panneau: position combo -> {settings.Position}");
            }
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
        // Sauvegarde différée : effectuée à la fermeture du panneau (SaveAllSettings).
        _mainWindow.RefreshDesktopPreview();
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
                        _mainWindow.SaveProfile(_profile);
                        _mainWindow.RefreshDesktopPreview();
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

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        CloseRequested?.Invoke(this, EventArgs.Empty);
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
            // Persister immédiatement la visibilité de cette icône (sans toucher aux positions).
            _store.SetIconVisibility(_profile.Id, vm.ItemKey, vm.Visible);

            // Mettre à jour le bureau virtuel réel en direct (si c'est le profil actif).
            _mainWindow.SetIconVisibilityLive(vm.ItemKey, vm.Visible);

            // Rafraîchir l'aperçu en direct.
            _mainWindow.RefreshDesktopPreview();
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
    }

    private void NotificationsSoundCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        _notificationSettings.Sound = NotificationsSoundCheck.IsChecked == true;
        _onNotificationSettingsChanged?.Invoke(_notificationSettings);
        _mainWindow.RefreshDesktopPreview();
    }

    private void NotificationsBannersCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        _notificationSettings.Banners = NotificationsBannersCheck.IsChecked == true;
        _onNotificationSettingsChanged?.Invoke(_notificationSettings);
        _mainWindow.RefreshDesktopPreview();
    }

    private void NotificationsPositionCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing || NotificationsPositionCombo.SelectedItem is not ComboBoxItem) return;
        _notificationSettings.Position = (NotificationPosition)NotificationsPositionCombo.SelectedIndex;
        _onNotificationSettingsChanged?.Invoke(_notificationSettings);
        _mainWindow.RefreshDesktopPreview();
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
    }

    private void NotificationsAnimationCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing || NotificationsAnimationCombo.SelectedItem is not ComboBoxItem) return;
        _notificationSettings.Animation = (NotificationAnimation)NotificationsAnimationCombo.SelectedIndex;
        _onNotificationSettingsChanged?.Invoke(_notificationSettings);
        _mainWindow.RefreshDesktopPreview();
    }

    /// <summary>Sauvegarde persistante de toutes les modifications effectuées dans le panneau.
    /// Appelée à la fermeture du panneau (MainWindow.CloseDesktopSettingsPanel).</summary>
    public void SaveAllSettings()
    {
        // Fond d'écran : sauvegarde le profil (inclut WallpaperPath).
        _mainWindow.SaveProfile(_profile);

        // Icônes : la visibilité est persistée immédiatement à chaque toggle
        // (IconVm_PropertyChanged). Rien à faire ici à la fermeture.

        // Barre des tâches : persistance JSON.
        TaskbarSettingsStore.Save(_taskbarSettings);

        // Notifications : persistance JSON.
        NotificationSettingsStore.Save(_notificationSettings);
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
            TaskbarPositionCombo.SelectedIndex = (int)_taskbarSettings.Position;
            TaskbarShapeCombo.SelectedIndex = (int)_taskbarSettings.Shape;
            TaskbarOpacityCombo.SelectedIndex = NearestOpacityIndex(_taskbarSettings.OpacityPercent);
            TaskbarAlignmentCombo.SelectedIndex = (int)_taskbarSettings.Alignment;
            TaskbarThicknessCombo.SelectedIndex = NearestThicknessIndex(_taskbarSettings.ThicknessDip);
            TaskbarShowOnAllMonitorsCheck.IsChecked = _taskbarSettings.ShowOnAllMonitors;
            TaskbarShowWindowsButtonCheck.IsChecked = _taskbarSettings.ShowWindowsButton;
            TaskbarShowTaskViewCheck.IsChecked = _taskbarSettings.ShowTaskViewButton;
            TaskbarLengthCombo.SelectedIndex = NearestLengthIndex(_taskbarSettings.LengthPercent);
            TaskbarNativeCombo.SelectedIndex = (int)_taskbarSettings.NativeTaskbar;
            BuildTaskbarColorButtons();
            RefreshTaskbarPinnedList();

            if (TaskbarIconSpacingSlider is not null)
                TaskbarIconSpacingSlider.Value = _taskbarSettings.IconSpacingDip;
            TaskbarIconSpacingValue.Text = $"{_taskbarSettings.IconSpacingDip:0} DIP";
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
        _onSettingsChanged?.Invoke(_taskbarSettings);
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
            _onSettingsChanged?.Invoke(_taskbarSettings);
        }
    }

    private void TaskbarEnabledCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        _taskbarSettings.Enabled = TaskbarEnabledCheck.IsChecked == true;
        _onSettingsChanged?.Invoke(_taskbarSettings);
    }

    private void TaskbarAutoHideCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        _taskbarSettings.AutoHide = TaskbarAutoHideCheck.IsChecked == true;
        _onSettingsChanged?.Invoke(_taskbarSettings);
    }

    private void TaskbarPositionCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing)
        {
            FileLog.Write("taskbar", $"Position combo ignoré pendant l'initialisation (index={TaskbarPositionCombo.SelectedIndex})");
            return;
        }
        if (TaskbarPositionCombo.SelectedItem is not ComboBoxItem)
        {
            FileLog.Write("taskbar", $"Position combo sans item sélectionné (index={TaskbarPositionCombo.SelectedIndex})");
            return;
        }
        _taskbarSettings.Position = (TaskbarPosition)TaskbarPositionCombo.SelectedIndex;
        FileLog.Write("taskbar", $"Position sélectionnée={_taskbarSettings.Position} (index={TaskbarPositionCombo.SelectedIndex}) -> application");
        _onSettingsChanged?.Invoke(_taskbarSettings);
    }

    private void TaskbarShapeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing || TaskbarShapeCombo.SelectedItem is not ComboBoxItem) return;
        _taskbarSettings.Shape = (TaskbarShape)TaskbarShapeCombo.SelectedIndex;
        _onSettingsChanged?.Invoke(_taskbarSettings);
    }

    private void TaskbarThicknessCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing || TaskbarThicknessCombo.SelectedItem is not ComboBoxItem item) return;
        if (item.Content is string content &&
            double.TryParse(content, System.Globalization.NumberStyles.Any,
                          System.Globalization.CultureInfo.InvariantCulture, out var val))
        {
            _taskbarSettings.ThicknessDip = val;
            _onSettingsChanged?.Invoke(_taskbarSettings);
        }
    }

    private void TaskbarLengthCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing || TaskbarLengthCombo.SelectedItem is not ComboBoxItem item) return;
        if (item.Content is string content && content.EndsWith(" %", StringComparison.Ordinal) &&
            int.TryParse(content[..^2], out var pct))
        {
            _taskbarSettings.LengthPercent = pct;
            _onSettingsChanged?.Invoke(_taskbarSettings);
        }
    }

    private void TaskbarOpacityCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing || TaskbarOpacityCombo.SelectedItem is not ComboBoxItem item) return;
        if (item.Content is string content && content.EndsWith(" %", StringComparison.Ordinal) &&
            int.TryParse(content[..^2], out var pct))
        {
            _taskbarSettings.OpacityPercent = pct;
            _onSettingsChanged?.Invoke(_taskbarSettings);
        }
    }

    private void TaskbarAlignmentCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing || TaskbarAlignmentCombo.SelectedItem is not ComboBoxItem) return;
        _taskbarSettings.Alignment = (TaskbarAlignment)TaskbarAlignmentCombo.SelectedIndex;
        _onSettingsChanged?.Invoke(_taskbarSettings);
    }

    private void TaskbarIconSpacingSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_initializing) return;
        _taskbarSettings.IconSpacingDip = (int)Math.Round(e.NewValue);
        TaskbarIconSpacingValue.Text = $"{_taskbarSettings.IconSpacingDip:0} DIP";
        _onSettingsChanged?.Invoke(_taskbarSettings);
    }

    private void TaskbarShowOnAllMonitorsCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        _taskbarSettings.ShowOnAllMonitors = TaskbarShowOnAllMonitorsCheck.IsChecked == true;
        _onSettingsChanged?.Invoke(_taskbarSettings);
    }

    private void TaskbarShowWindowsButtonCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        _taskbarSettings.ShowWindowsButton = TaskbarShowWindowsButtonCheck.IsChecked == true;
        _onSettingsChanged?.Invoke(_taskbarSettings);
    }

    private void TaskbarShowTaskViewCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        _taskbarSettings.ShowTaskViewButton = TaskbarShowTaskViewCheck.IsChecked == true;
        _onSettingsChanged?.Invoke(_taskbarSettings);
    }

    private void TaskbarNativeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing || TaskbarNativeCombo.SelectedItem is not ComboBoxItem) return;
        _taskbarSettings.NativeTaskbar = (NativeTaskbarVisibility)TaskbarNativeCombo.SelectedIndex;
        _onSettingsChanged?.Invoke(_taskbarSettings);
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
            _onSettingsChanged?.Invoke(_taskbarSettings);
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
