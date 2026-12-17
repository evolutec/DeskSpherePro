using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using DeskSphere.App.Localization;
using DeskSphere.Core;
using Microsoft.Win32;

namespace DeskSphere.App;

/// <summary>
/// Modale de configuration du fond d'écran.
/// </summary>
public partial class WallpaperSettingsDialog : Window
{
    private readonly MainWindow _mainWindow;
    private readonly DesktopProfile _profile;
    private bool _isLoading;

    public WallpaperSettingsDialog(MainWindow mainWindow, DesktopProfile profile)
    {
        InitializeComponent();
        _mainWindow = mainWindow;
        _profile = profile;

        Loaded += (_, _) => RefreshCatalog();
    }

    private void RefreshCatalog()
    {
        if (_isLoading) return;
        _isLoading = true;

        try
        {
            // Mark selected
            string? currentPath = _profile.WallpaperPath;
            foreach (var wp in _mainWindow.AvailableWallpapers)
            {
                wp.IsSelected = string.Equals(wp.FullPath, currentPath, StringComparison.OrdinalIgnoreCase);
            }

            WallpaperCatalog.ItemsSource = null;
            WallpaperCatalog.ItemsSource = _mainWindow.AvailableWallpapers;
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

        if (dlg.ShowDialog(this) == true)
        {
            foreach (string file in dlg.FileNames)
            {
                try
                {
                    _mainWindow.AddWallpaperFile(file);
                }
                catch
                {
                    // Log error but continue
                }
            }
            RefreshCatalog();
        }
    }

    private void BrowseWallpaper_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = Loc.Get("Wallpaper_Browse"),
            Filter = "Images|*.jpg;*.jpeg;*.png;*.bmp;*.webp|Tous les fichiers|*.*"
        };

        if (dlg.ShowDialog(this) == true)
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
            RefreshCatalog();
        }
    }

    private void ApplyWallpaperPath(string path)
    {
        _profile.WallpaperPath = path;
        _mainWindow.SaveProfile(_profile);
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
                    // If this was the current wallpaper, clear it
                    if (string.Equals(_profile.WallpaperPath, item.FullPath, StringComparison.OrdinalIgnoreCase))
                    {
                        _profile.WallpaperPath = null;
                        _mainWindow.SaveProfile(_profile);
                        _mainWindow.RefreshDesktopPreview();
                    }
                    RefreshCatalog();
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"{Loc.Get("Common_Error")}: {ex.Message}", Loc.Get("Common_Error"), MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }
}
