using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DeskSphere.App.Localization;
using DeskSphere.Core.Localization;

namespace DeskSphere.App;

/// <summary>
/// Panneau de paramètres intégré à la fenêtre principale (colonne de contenu).
/// </summary>
public partial class SettingsPanel : UserControl
{
    private bool _syncing;

    public event EventHandler? CloseRequested;
    public event Action<string>? ThemeSelected;
    public event Action<string>? AccentSelected;
    public event Action<string>? BundleSelected;
    public event Action<string>? LanguageSelected;
    public event Action<bool>? TitleBarMoverToggled;

    public SettingsPanel()
    {
        InitializeComponent();
        BuildLanguageButtons();
    }

    /// <summary>
    /// Met à jour l'état visuel du panneau avec les valeurs actuelles de l'application.
    /// </summary>
    public void SyncState(string currentTheme, string currentAccent, string currentBundle, string currentLanguage, bool titleBarMoverEnabled)
    {
        _syncing = true;
        try
        {
            UpdateThemeButtons(currentTheme);
            UpdateAccentButtons(currentAccent);
            UpdateBundleButtons(currentBundle);
            UpdateLanguageButtons(currentLanguage);
            TitleBarMoverCheck.IsChecked = titleBarMoverEnabled;
        }
        finally
        {
            _syncing = false;
        }
    }

    private void BuildLanguageButtons()
    {
        LanguagePanel.Children.Clear();
        var langStyle = TryFindResource("Ds.LanguageButton") as Style;

        foreach (var (code, nativeName) in AppCulture.Supported)
        {
            var radio = new RadioButton
            {
                Content = nativeName,
                Tag = code,
                GroupName = "SettingsLanguageGroup",
                IsChecked = string.Equals(Loc.Current, code, StringComparison.Ordinal)
            };
            if (langStyle is not null)
                radio.Style = langStyle;

            radio.Checked += (_, _) =>
            {
                if (_syncing) return;
                LanguageSelected?.Invoke(code);
            };
            LanguagePanel.Children.Add(radio);
        }
    }

    private void UpdateThemeButtons(string activeTheme)
    {
        var primary = TryFindResource("Ds.Button.Primary") as Style;
        var secondary = TryFindResource("Ds.ThemeButton") as Style;

        foreach (var child in ThemePanel.Children)
        {
            if (child is not Button btn) continue;
            bool isActive = string.Equals(btn.Tag as string, activeTheme, StringComparison.OrdinalIgnoreCase);
            btn.Style = isActive ? primary : secondary;
            btn.Padding = new Thickness(12, 8, 12, 8);
            btn.FontSize = 13;
            btn.MinWidth = 112;
            btn.Margin = new Thickness(0, 0, 8, 8);
            btn.IsEnabled = true;
        }
    }

    private void UpdateAccentButtons(string activeHex)
    {
        foreach (var child in AccentPanel.Children)
        {
            if (child is not Button btn) continue;
            bool isActive = string.Equals(btn.Tag as string, activeHex, StringComparison.OrdinalIgnoreCase);
            btn.Content = isActive ? "✓" : "";
            btn.BorderBrush = isActive ? (TryFindResource("DsForeground") as Brush ?? Brushes.White) : Brushes.Transparent;
            btn.BorderThickness = isActive ? new Thickness(2) : new Thickness(0);
        }
    }

    private void UpdateBundleButtons(string activeBundle)
    {
        var primary = TryFindResource("Ds.Button.Primary") as Style;
        var secondary = TryFindResource("Ds.BundleButton") as Style;

        foreach (var child in BundlePanel.Children)
        {
            if (child is not Button btn) continue;
            bool isActive = string.Equals(btn.Tag as string, activeBundle, StringComparison.OrdinalIgnoreCase);
            btn.Style = isActive ? primary : secondary;
            btn.Padding = new Thickness(12, 8, 12, 8);
            btn.FontSize = 13;
            btn.MinWidth = 104;
            btn.Margin = new Thickness(0, 0, 8, 8);
        }
    }

    private void UpdateLanguageButtons(string activeLanguage)
    {
        foreach (var child in LanguagePanel.Children)
        {
            if (child is RadioButton radio)
                radio.IsChecked = string.Equals(radio.Tag as string, activeLanguage, StringComparison.Ordinal);
        }
    }

    private void ThemeButton_Click(object sender, RoutedEventArgs e)
    {
        if (_syncing || sender is not Button btn || btn.Tag is not string mode) return;
        UpdateThemeButtons(mode);
        ThemeSelected?.Invoke(mode);
    }

    private void AccentButton_Click(object sender, RoutedEventArgs e)
    {
        if (_syncing || sender is not Button btn || btn.Tag is not string hex) return;
        UpdateAccentButtons(hex);
        AccentSelected?.Invoke(hex);
    }

    private void BundleButton_Click(object sender, RoutedEventArgs e)
    {
        if (_syncing || sender is not Button btn || btn.Tag is not string bundle) return;
        UpdateBundleButtons(bundle);
        BundleSelected?.Invoke(bundle);
    }

    private void TitleBarMoverCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncing) return;
        TitleBarMoverToggled?.Invoke(TitleBarMoverCheck.IsChecked == true);
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }
}
