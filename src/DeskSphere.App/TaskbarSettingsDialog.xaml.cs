using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DeskSphere.App.Localization;
using DeskSphere.Core;
using DeskSphere.Core.Taskbar;

namespace DeskSphere.App;

/// <summary>
/// Modale de configuration de la barre des tâches.
/// </summary>
public partial class TaskbarSettingsDialog : Window
{
    private readonly DeskStore _store;
    private readonly DesktopProfile _profile;
    private readonly TaskbarSettings _settings;
    private readonly Func<string, ImageSource?> _iconExtractor;
    private readonly Action<TaskbarSettings> _onSettingsChanged;
    private bool _initializing;

    public TaskbarSettingsDialog(DeskStore store, DesktopProfile profile, TaskbarSettings settings, Func<string, ImageSource?> iconExtractor, Action<TaskbarSettings> onSettingsChanged)
    {
        InitializeComponent();
        _store = store;
        _profile = profile;
        _settings = settings;
        _iconExtractor = iconExtractor;
        _onSettingsChanged = onSettingsChanged;

        Loaded += (_, _) => InitUI();
    }

    private void InitUI()
    {
        _initializing = true;
        try
        {
            TaskbarEnabledCheck.IsChecked = _settings.Enabled;
            TaskbarAutoHideCheck.IsChecked = _settings.AutoHide;
            TaskbarPositionCombo.SelectedIndex = (int)_settings.Position;
            TaskbarShapeCombo.SelectedIndex = (int)_settings.Shape;
            TaskbarOpacityCombo.SelectedIndex = NearestOpacityIndex(_settings.OpacityPercent);
            TaskbarAlignmentCombo.SelectedIndex = (int)_settings.Alignment;
            TaskbarThicknessCombo.SelectedIndex = NearestThicknessIndex(_settings.ThicknessDip);
            if (TaskbarHeightCombo is not null)
                TaskbarHeightCombo.SelectedIndex = NearestThicknessIndex(_settings.HeightDip);
            TaskbarShowOnAllMonitorsCheck.IsChecked = _settings.ShowOnAllMonitors;
            TaskbarShowWindowsButtonCheck.IsChecked = _settings.ShowWindowsButton;
            TaskbarShowTaskViewCheck.IsChecked = _settings.ShowTaskViewButton;
            TaskbarLengthCombo.SelectedIndex = NearestLengthIndex(_settings.LengthPercent);
            TaskbarNativeCombo.SelectedIndex = (int)_settings.NativeTaskbar;
            BuildTaskbarColorButtons();
            RefreshTaskbarPinnedList();

            if (TaskbarIconSpacingSlider is not null)
                TaskbarIconSpacingSlider.Value = _settings.IconSpacingDip;
            if (TaskbarIconSpacingValue is not null)
                TaskbarIconSpacingValue.Text = $"{_settings.IconSpacingDip:0} DIP";
        }
        finally
        {
            _initializing = false;
        }
    }

    // ---- Helpers d'index ----
    private static int NearestOpacityIndex(int opacity)
    {
        int[] choices = { 50, 70, 85, 100 };
        int best = 0, bestDiff = int.MaxValue;
        for (int i = 0; i < choices.Length; i++)
        {
            int diff = Math.Abs(choices[i] - opacity);
            if (diff < bestDiff) { bestDiff = diff; best = i; }
        }
        return best;
    }

    private static int NearestThicknessIndex(double thickness)
    {
        double[] choices = { 36, 44, 56, 72, 88, 104 };
        int best = 0; double bestDiff = double.MaxValue;
        for (int i = 0; i < choices.Length; i++)
        {
            double diff = Math.Abs(choices[i] - thickness);
            if (diff < bestDiff) { bestDiff = diff; best = i; }
        }
        return best;
    }

    private static int NearestLengthIndex(int length)
    {
        int[] choices = { 50, 65, 75, 85, 100 };
        int best = 0, bestDiff = int.MaxValue;
        for (int i = 0; i < choices.Length; i++)
        {
            int diff = Math.Abs(choices[i] - length);
            if (diff < bestDiff) { bestDiff = diff; best = i; }
        }
        return best;
    }

    // ---- Onglets ----
    private void TaskbarTabControl_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (TaskbarTabContent == null) return;
        int idx = TaskbarTabControl.SelectedIndex;
        TaskbarTabAppearance.Visibility = idx == 0 ? Visibility.Visible : Visibility.Collapsed;
        TaskbarTabTray.Visibility = idx == 1 ? Visibility.Visible : Visibility.Collapsed;
        TaskbarTabIcons.Visibility = idx == 2 ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---- Apparence ----
    private void TaskbarEnabledCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        _settings.Enabled = TaskbarEnabledCheck.IsChecked == true;
        _onSettingsChanged?.Invoke(_settings);
    }

    private void TaskbarAutoHideCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        _settings.AutoHide = TaskbarAutoHideCheck.IsChecked == true;
        _onSettingsChanged?.Invoke(_settings);
    }

    private void TaskbarPositionCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing) return;
        _settings.Position = (TaskbarPosition)TaskbarPositionCombo.SelectedIndex;
        _onSettingsChanged?.Invoke(_settings);
    }

    private void TaskbarShapeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing) return;
        _settings.Shape = (TaskbarShape)TaskbarShapeCombo.SelectedIndex;
        _onSettingsChanged?.Invoke(_settings);
    }

    private void TaskbarThicknessCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing) return;
        double[] choices = { 36, 44, 56, 72, 88, 104 };
        int idx = TaskbarThicknessCombo.SelectedIndex;
        if (idx >= 0 && idx < choices.Length)
        {
            _settings.ThicknessDip = choices[idx];
            _onSettingsChanged?.Invoke(_settings);
        }
    }

    private void TaskbarHeightCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing) return;
        double[] choices = { 36, 44, 56, 72, 88, 104 };
        int idx = TaskbarHeightCombo.SelectedIndex;
        if (idx >= 0 && idx < choices.Length)
        {
            _settings.HeightDip = choices[idx];
            _onSettingsChanged?.Invoke(_settings);
        }
    }

    private void TaskbarLengthCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing) return;
        int[] choices = { 50, 65, 75, 85, 100 };
        int idx = TaskbarLengthCombo.SelectedIndex;
        if (idx >= 0 && idx < choices.Length)
        {
            _settings.LengthPercent = choices[idx];
            _onSettingsChanged?.Invoke(_settings);
        }
    }

    private void TaskbarOpacityCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing) return;
        int[] choices = { 50, 70, 85, 100 };
        int idx = TaskbarOpacityCombo.SelectedIndex;
        if (idx >= 0 && idx < choices.Length)
        {
            _settings.OpacityPercent = choices[idx];
            _onSettingsChanged?.Invoke(_settings);
        }
    }

    // ---- Zone de notification ----
    private void TaskbarShowOnAllMonitorsCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        _settings.ShowOnAllMonitors = TaskbarShowOnAllMonitorsCheck.IsChecked == true;
        _onSettingsChanged?.Invoke(_settings);
    }

    private void TaskbarNativeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing) return;
        _settings.NativeTaskbar = (NativeTaskbarVisibility)TaskbarNativeCombo.SelectedIndex;
        _onSettingsChanged?.Invoke(_settings);
    }

    private void TaskbarShowWindowsButtonCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        _settings.ShowWindowsButton = TaskbarShowWindowsButtonCheck.IsChecked == true;
        _onSettingsChanged?.Invoke(_settings);
    }

    private void TaskbarShowTaskViewCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        _settings.ShowTaskViewButton = TaskbarShowTaskViewCheck.IsChecked == true;
        _onSettingsChanged?.Invoke(_settings);
    }

    // ---- Icônes ----
    private void TaskbarAlignmentCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing) return;
        _settings.Alignment = (TaskbarAlignment)TaskbarAlignmentCombo.SelectedIndex;
        _onSettingsChanged?.Invoke(_settings);
    }

    private void TaskbarIconSpacingSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_initializing) return;
        _settings.IconSpacingDip = (int)Math.Round(e.NewValue);
        TaskbarIconSpacingValue.Text = $"{_settings.IconSpacingDip:0} DIP";
        _onSettingsChanged?.Invoke(_settings);
    }

    // ---- Couleurs ----
    private void BuildTaskbarColorButtons()
    {
        TaskbarColorPanel.Children.Clear();
        string[] colors =
        {
            "#101828", "#1E1E2E", "#232733", "#1D4ED8",
            "#6D28D9", "#9333EA", "#C026D3", "#DB2777",
            "#0E7490", "#0D9488", "#14532D", "#166534",
            "#B45309", "#C2410C", "#F8FAFC", "#E2E8F0",
        };

        foreach (string hex in colors)
        {
            var btn = new Button
            {
                Tag = hex,
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)),
                Style = TryFindResource("Ds.AccentButton") as Style,
                ToolTip = hex,
                Margin = new Thickness(0, 0, 8, 8),
                Width = 38,
                Height = 38
            };
            btn.Click += TaskbarColorButton_Click;
            if (string.Equals(hex, _settings.ColorHex, StringComparison.OrdinalIgnoreCase))
            {
                btn.BorderBrush = TryFindResource("DsAccent") as Brush;
                btn.BorderThickness = new Thickness(2);
            }
            TaskbarColorPanel.Children.Add(btn);
        }
    }

    private void TaskbarColorButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string hex) return;
        _settings.ColorHex = hex;
        BuildTaskbarColorButtons(); // refresh selection ring
        _onSettingsChanged?.Invoke(_settings);
    }

    // ---- Épinglages ----
    private void RefreshTaskbarPinnedList()
    {
        TaskbarPinnedPanel.Children.Clear();

        foreach (var app in _settings.PinnedApps)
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

        TaskbarPinnedStatus.Text = $"{_settings.PinnedApps.Count} application(s) épinglée(s)";
    }

    private void AddTaskbarPinned_Click(object sender, RoutedEventArgs e)
    {
        // TODO: Open file picker for .exe/.lnk
        // For now, placeholder
    }

    private void RemovePinned_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is PinnedTaskbarApp app)
        {
            _settings.PinnedApps.Remove(app);
            RefreshTaskbarPinnedList();
            _onSettingsChanged?.Invoke(_settings);
        }
    }

    // ---- Fermeture ----
    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        TaskbarSettingsStore.Save(_settings, _profile.Slug);
        DialogResult = true;
        Close();
    }
}
