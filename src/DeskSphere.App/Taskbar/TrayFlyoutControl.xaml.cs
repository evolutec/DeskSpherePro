using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace DeskSphere.App.Taskbar;

/// <summary>
/// Contenu du flyout de zone de notification (volume, batterie, réseau, etc.).
/// Hérité de <see cref="UserControl"/> (jamais <see cref="Window"/>) conformément à
/// la règle #1 d'AGENTS.md : injectable dans un <see cref="TooltipFlyout"/> ou
/// dans <see cref="DesktopSettingsPanel"/>.
///
/// Règles AGENTS.md appliquées :
/// - Racine UserControl, Background="Transparent" (règle #1)
/// - Pas de bouton fermer (règle #2) : fermeture gérée par l'hôte
/// - Design léger, cartes borderless, padding réduit (règle #3)
/// - ScrollViewer avec MaxHeight/MaxWidth bornés (règle #4)
/// - Pas de Grid inutile, StackPanel plat (règle #7)
/// </summary>
public partial class TrayFlyoutControl : UserControl
{
    private readonly StackPanel _contentPanel;

    public TrayFlyoutControl()
    {
        InitializeComponent();
        _contentPanel = ContentPanel;
    }

    /// <summary>Vide tout le contenu du flyout.</summary>
    public void Clear()
    {
        _contentPanel.Children.Clear();
    }

    /// <summary>Ajoute un élément UI au contenu du flyout.</summary>
    public void Add(UIElement element)
    {
        _contentPanel.Children.Add(element);
    }

    /// <summary>Ajoute un en-tête avec symbole et titre.</summary>
    public void AddHeader(string symbol, string text)
    {
        var header = new Grid { Margin = new Thickness(0, 0, 0, 14) };
        var icon = new Border
        {
            Width = 38,
            Height = 38,
            CornerRadius = new CornerRadius(12),
            Background = new SolidColorBrush(Color.FromArgb(34, 127, 219, 255)),
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = new TextBlock
            {
                Text = symbol,
                FontSize = 19,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        var labels = new StackPanel
        {
            Margin = new Thickness(50, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = text, FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White },
                new TextBlock { Text = "DeskSphere", FontSize = 10.5, Foreground = new SolidColorBrush(Color.FromRgb(0xA7, 0xB0, 0xBE)), Margin = new Thickness(0, 2, 0, 0) },
            },
        };
        header.Children.Add(icon);
        header.Children.Add(labels);
        _contentPanel.Children.Add(header);
    }

    /// <summary>Ajoute une ligne de texte.</summary>
    public void AddLine(string text, double fontSize = 12, bool muted = false)
    {
        _contentPanel.Children.Add(new TextBlock
        {
            Text = text,
            FontSize = fontSize,
            Foreground = muted ? new SolidColorBrush(Color.FromRgb(0xA7, 0xB0, 0xBE)) : Brushes.White,
            TextWrapping = System.Windows.TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 6),
        });
    }

    /// <summary>Ajoute un séparateur.</summary>
    public void AddDivider()
    {
        _contentPanel.Children.Add(new Border
        {
            Height = 1,
            Background = new SolidColorBrush(Color.FromArgb(30, 255, 255, 255)),
            Margin = new Thickness(0, 8, 0, 10),
        });
    }

    /// <summary>Ajoute une puce de statut (connecté/déconnecté, actif/inactif).</summary>
    public void AddStatus(string text, bool active, string? detail = null)
    {
        var labels = new StackPanel();
        labels.Children.Add(new TextBlock
        {
            Text = text,
            Foreground = Brushes.White,
            FontSize = 12.5,
            FontWeight = FontWeights.Medium,
        });
        if (!string.IsNullOrWhiteSpace(detail))
            labels.Children.Add(new TextBlock
            {
                Text = detail,
                Foreground = new SolidColorBrush(Color.FromRgb(0xA7, 0xB0, 0xBE)),
                FontSize = 10.5,
                Margin = new Thickness(0, 2, 0, 0),
            });

        var content = new StackPanel { Orientation = Orientation.Horizontal };
        var color = active ? Color.FromRgb(0x7F, 0xDB, 0xA4) : Color.FromRgb(0xFF, 0x78, 0x78);
        content.Children.Add(new Ellipse
        {
            Width = 8,
            Height = 8,
            Fill = new SolidColorBrush(color),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 9, 0),
        });
        content.Children.Add(labels);

        _contentPanel.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(10),
            Background = active
                ? new SolidColorBrush(Color.FromArgb(24, 127, 219, 164))
                : new SolidColorBrush(Color.FromArgb(24, 255, 120, 120)),
            Padding = new Thickness(11, 9, 11, 9),
            Margin = new Thickness(0, 0, 0, 8),
            Child = content,
        });
    }

    /// <summary>Ajoute un bouton.</summary>
    public void AddButton(string text, Action onClick)
    {
        var button = new Button
        {
            Content = text,
            Background = new SolidColorBrush(Color.FromArgb(255, 46, 52, 70)),
            Foreground = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.FromArgb(30, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 9, 12, 9),
            Margin = new Thickness(0, 8, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Focusable = false,
        };
        button.Click += (_, _) => onClick();
        _contentPanel.Children.Add(button);
    }

    /// <summary>Ajoute un contrôle UI arbitraire (ex. slider, liste).</summary>
    public void AddControl(FrameworkElement control, double marginBottom = 8)
    {
        control.Margin = new Thickness(0, 0, 0, marginBottom);
        _contentPanel.Children.Add(control);
    }
}
