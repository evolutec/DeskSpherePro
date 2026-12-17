using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DeskSphere.App.Localization;

namespace DeskSphere.App;

/// <summary>
/// Panneau de création et d'édition d'espace (profil) intégré à la fenêtre principale.
/// </summary>
public partial class ProfilePanel : UserControl
{
    private bool _isCreationMode;
    private bool _normalizingName;

    public event EventHandler? CloseRequested;
    public event Action<string, bool>? SaveRequested;
    public event EventHandler? SwitchRequested;
    public event EventHandler? DeleteRequested;

    public string ProfileName => ProfileNameBox.Text;

    public ProfilePanel()
    {
        InitializeComponent();
    }

    /// <summary>
    /// Configure le panneau pour créer un nouvel espace ou modifier un espace existant.
    /// </summary>
    public void Load(string initialName, bool isCreationMode, bool canDelete)
    {
        _isCreationMode = isCreationMode;

        HeaderTitleText.Text = isCreationMode ? Loc.Get("Tooltip_NewProfile") : Loc.Get("Tab_Profile");
        HeaderSubtitleText.Text = isCreationMode
            ? Loc.Get("Profile_InfoHeading")
            : initialName;

        SaveProfileButton.Content = Loc.Get("Profile_Save");
        SwitchProfileButton.Visibility = isCreationMode ? Visibility.Collapsed : Visibility.Visible;
        DeleteProfileButton.Visibility = (!isCreationMode && canDelete) ? Visibility.Visible : Visibility.Collapsed;

        ProfileNameBox.Text = initialName;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            ProfileNameBox.Focus();
            ProfileNameBox.SelectAll();
        }));
    }

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        SaveRequested?.Invoke(ProfileNameBox.Text, _isCreationMode);
    }

    private void SwitchButton_Click(object sender, RoutedEventArgs e)
    {
        SwitchRequested?.Invoke(this, EventArgs.Empty);
    }

    private void DeleteButton_Click(object sender, RoutedEventArgs e)
    {
        DeleteRequested?.Invoke(this, EventArgs.Empty);
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    private void ProfileNameBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_normalizingName) return;
        string text = ProfileNameBox.Text;
        if (text.Length > 0 && char.IsLower(text[0]))
        {
            _normalizingName = true;
            try
            {
                int caret = ProfileNameBox.CaretIndex;
                ProfileNameBox.Text = char.ToUpper(text[0]) + text[1..];
                ProfileNameBox.CaretIndex = Math.Min(caret, ProfileNameBox.Text.Length);
            }
            finally
            {
                _normalizingName = false;
            }
        }
    }

    private void ProfileNameBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            SaveRequested?.Invoke(ProfileNameBox.Text, _isCreationMode);
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            CloseRequested?.Invoke(this, EventArgs.Empty);
        }
    }
}
