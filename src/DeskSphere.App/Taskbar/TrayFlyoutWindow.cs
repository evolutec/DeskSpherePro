using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using DeskSphere.Core;
using DeskSphere.Core.Taskbar;

namespace DeskSphere.App.Taskbar;

/// <summary>
/// Flyout intégré de la zone de notification : une carte DeskSphere ancrée à la
/// barre custom (au-dessus/en-dessous/sur le côté, près de l'icône cliquée),
/// jamais le panneau natif de la barre Windows. Une seule instance réutilisable,
/// contenu reconstruit à chaque ouverture (volume, batterie, réseau…).
/// </summary>
public sealed class TrayFlyoutWindow : Window, IDisposable
{
    private const double BarGapDip = 18;
    private readonly StackPanel _panel = new();
    private readonly DispatcherTimer _hideTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private bool _disposed;

    /// <summary>Clé de l'icône dont le flyout est ouvert (bascule au re-clic).</summary>
    public string? OpenKey { get; private set; }

    public TrayFlyoutWindow()
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        // Hauteur (et largeur) calculées sur le contenu : sans SizeToContent, Height=NaN
        // figeait la fenêtre à ~880 DIP — le flyout apparaissait plein écran au-dessus de la barre.
        SizeToContent = SizeToContent.WidthAndHeight;
        AllowsTransparency = true;
        Background = System.Windows.Media.Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Focusable = false;
        MouseEnter += (_, _) => _hideTimer.Stop();
        MouseLeave += (_, _) => { _hideTimer.Stop(); _hideTimer.Start(); };
        _hideTimer.Tick += (_, _) => { _hideTimer.Stop(); HideFlyout(); };
        Closed += (_, _) => _hideTimer.Stop();

        var card = new Border
        {
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(50, 255, 255, 255)),
            Background = new SolidColorBrush(Color.FromArgb(245, 32, 37, 48)),
            Padding = new Thickness(16, 14, 16, 14),
            Effect = new DropShadowEffect
            {
                Color = Colors.Black,
                Opacity = 0.34,
                BlurRadius = 24,
                ShadowDepth = 5,
            },
            Child = _panel,
        };
        Content = card;
    }

    /// <summary>
    /// Affiche le contenu près de l'icône (rectangle écran en DIP), du côté opposé
    /// au bord ancré de la barre, borné au moniteur (rectangle écran en DIP).
    /// </summary>
    public void ShowAnchored(string key, UIElement content, double widthDip,
        Rect iconDip, TaskbarPosition barPosition, Rect monitorDip)
    {
        OpenKey = key;
        _hideTimer.Stop();
        _panel.Children.Clear();
        // Largeur utile = largeur demandée moins le padding de la carte (14+14) :
        // le contenu (textes à retour à la ligne, slider) se mesure dans cette largeur.
        _panel.Width = Math.Max(120, widthDip - 28);
        if (content is FrameworkElement frameworkContent) frameworkContent.MaxWidth = _panel.Width;
        _panel.Children.Add(content);

        if (!IsVisible) Show();
        UpdateLayout();
        FileLog.Write("taskbar", $"Flyout {key} : {ActualWidth:0}x{ActualHeight:0} DIP, enfants={_panel.Children.Count}");

        double w = ActualWidth;
        double h = ActualHeight;
        double left, top;
        switch (barPosition)
        {
            case TaskbarPosition.Top:
                left = Clamp(iconDip.Right - w, monitorDip.Left, monitorDip.Right - w);
                top = Clamp(iconDip.Bottom + BarGapDip, monitorDip.Top, Math.Max(monitorDip.Top, monitorDip.Bottom - h));
                break;
            case TaskbarPosition.Left:
                left = Clamp(iconDip.Right + BarGapDip, monitorDip.Left, Math.Max(monitorDip.Left, monitorDip.Right - w));
                top = Clamp(iconDip.Bottom - h, monitorDip.Top, monitorDip.Bottom - h);
                break;
            case TaskbarPosition.Right:
                left = Clamp(iconDip.Left - w - BarGapDip, monitorDip.Left, Math.Max(monitorDip.Left, monitorDip.Right - w));
                top = Clamp(iconDip.Bottom - h, monitorDip.Top, monitorDip.Bottom - h);
                break;
            default: // Bottom : au-dessus de l'icône avec un espace respirable
                left = Clamp(iconDip.Right - w, monitorDip.Left, monitorDip.Right - w);
                top = Clamp(iconDip.Top - h - BarGapDip, monitorDip.Top, Math.Max(monitorDip.Top, monitorDip.Bottom - h));
                break;
        }
        Left = left;
        Top = top;
    }

    /// <summary>Ferme le flyout (sans le détruire : réutilisable).</summary>
    public void HideFlyout()
    {
        _hideTimer.Stop();
        OpenKey = null;
        try { Hide(); } catch { /* fenêtre déjà fermée */ }
    }

    public bool IsOpenFor(string key) => IsVisible && string.Equals(OpenKey, key, StringComparison.Ordinal);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _hideTimer.Stop();
        try { Close(); } catch { /* déjà fermée */ }
    }

    private static double Clamp(double value, double min, double max)
    {
        if (max < min) return min;
        return Math.Min(Math.Max(value, min), max);
    }
}
