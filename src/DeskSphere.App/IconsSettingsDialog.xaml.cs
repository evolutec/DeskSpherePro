using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DeskSphere.App.Localization;
using DeskSphere.Core;
using DeskSphere.Windows;

namespace DeskSphere.App;

/// <summary>
/// Modale de configuration des icônes du bureau.
/// </summary>
public partial class IconsSettingsDialog : Window
{
    private readonly DeskStore _store;
    private readonly DesktopProfile _profile;
    private readonly IconVisibilityService _iconVisibility;
    private readonly DesktopFolderService _folders;
    private readonly Func<string, ImageSource?> _iconExtractor;
    private readonly ObservableCollection<IconCatalogViewModel> _iconVMs = new();
    private bool _isLoading;

    public IconsSettingsDialog(DeskStore store, DesktopProfile profile, IconVisibilityService iconVisibility, DesktopFolderService folders, Func<string, ImageSource?> iconExtractor)
    {
        InitializeComponent();
        _store = store;
        _profile = profile;
        _iconVisibility = iconVisibility;
        _folders = folders;
        _iconExtractor = iconExtractor;

        Loaded += (_, _) => LoadIconCatalog();
    }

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

            // Dossiers où retrouver le fichier réel de chaque entrée (pour sa vraie icône),
            // par ordre de priorité : bureau affiché, stash du profil, dossier d'origine, profils/stashs.
            var userDirs = new List<string?>
            {
                _folders.GetCurrentDesktopFolder(),
                _iconVisibility.StashDirForSlug(_profile.Slug),
                _store.GetMeta("desktopFolder.beforeFirstSwitch"),
            };
            foreach (var p in _store.ListProfiles(includeDeleted: true))
            {
                userDirs.Add(string.IsNullOrWhiteSpace(p.DesktopFolderPath)
                    ? DeskPaths.DesktopFolderForSlug(p.Slug) : p.DesktopFolderPath);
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
                if (path is null)
                    continue; // fichier introuvable sur le disque : retiré de la liste après scan
                var vm = new IconCatalogViewModel(item, visible, path is null ? null : _iconExtractor(path), path is not null);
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
                    ? DeskPaths.DesktopFolderForSlug(p.Slug) : p.DesktopFolderPath);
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
                if (path is null)
                    continue;
                var vm = new IconCatalogViewModel(item, visible, path is null ? null : _iconExtractor(path), path is not null);
                _iconVMs.Add(vm);
            }

            IconCatalogList.ItemsSource = _iconVMs;
            IconCatalogStatus.Text = _iconVMs.Count == 0
                ? Loc.Get("Icons_CatalogEmpty")
                : Loc.Format("Icons_KnownForFormat", _iconVMs.Count, _profile.Name);

            // Persist visibility immediately
            SaveVisibility();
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

    private void SaveVisibility()
    {
        var toSave = _iconVMs
            .Where(vm => vm.Visible)
            .Select(vm => new IconLayoutItem(
                vm.DisplayName,
                "monitor:primary", // Default monitor
                96, // Default DPI
                0,  // PosX
                0)) // PosY
            .ToList();

        _store.SaveVisibleIconLayout(_profile.Id, toSave);
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        SaveVisibility();
        DialogResult = true;
        Close();
    }
}
