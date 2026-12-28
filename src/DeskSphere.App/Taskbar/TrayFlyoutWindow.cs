using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using DeskSphere.Core;
using DeskSphere.Core.Taskbar;

namespace DeskSphere.App.Taskbar;

/// <summary>
/// Flyout intégré de la zone de notification : une carte DeskSphere ancrée à la
/// barre custom (au-dessus/en-dessous/sur le côté, près de l'icône cliquée),
/// jamais le panneau natif de la barre Windows. Une seule instance réutilisable,
/// contenu reconstruit à chaque ouverture (volume, batterie, réseau…).
///
/// Conformément à AGENTS.md règle #1, le contenu du dialog est un
/// <see cref="TrayFlyoutControl"/> (UserControl, jamais Window). Cette fenêtre
/// n'est qu'un conteneur de positionnement léger (Left/Top/Show/Hide) sans
/// décorations ; tout le design réside dans le UserControl hébergé.
/// </summary>
public sealed class TrayFlyoutWindow : Window, IDisposable
{
    private const double BarGapDip = 18;
    private readonly TrayFlyoutControl _control = new();
    private readonly DispatcherTimer _hideTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private bool _disposed;

    /// <summary>Clé de l'icône dont le flyout est ouvert (bascule au re-clic).</summary>
    public string? OpenKey { get; private set; }

    public TrayFlyoutWindow()
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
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

        Content = _control;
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
        _control.Clear();
        _control.Add(content);

        if (!IsVisible) Show();
        UpdateLayout();
        FileLog.Write("taskbar", $"Flyout {key} : {ActualWidth:0}x{ActualHeight:0} DIP");

        double w = ActualWidth;
        double h = ActualHeight;

        // Centre le flyout sur l'icône d'ancrage (mieux qu'un alignement à droite/bas),
        // puis borne le résultat dans le moniteur pour qu'il reste entièrement visible.
        double iconCenterX = iconDip.Left + iconDip.Width / 2;
        double iconCenterY = iconDip.Top + iconDip.Height / 2;

        double left, top;
        switch (barPosition)
        {
            case TaskbarPosition.Top:
                // Sous l'icône, centrée horizontalement sur l'icône.
                left = Clamp(iconCenterX - w / 2, monitorDip.Left, monitorDip.Right - w);
                top = Clamp(iconDip.Bottom + BarGapDip, monitorDip.Top, Math.Max(monitorDip.Top, monitorDip.Bottom - h));
                break;
            case TaskbarPosition.Left:
                // À droite de l'icône, centrée verticalement sur l'icône.
                left = Clamp(iconDip.Right + BarGapDip, monitorDip.Left, Math.Max(monitorDip.Left, monitorDip.Right - w));
                top = Clamp(iconCenterY - h / 2, monitorDip.Top, Math.Max(monitorDip.Top, monitorDip.Bottom - h));
                break;
            case TaskbarPosition.Right:
                // À gauche de l'icône, centrée verticalement sur l'icône.
                left = Clamp(iconDip.Left - w - BarGapDip, monitorDip.Left, Math.Max(monitorDip.Left, monitorDip.Right - w));
                top = Clamp(iconCenterY - h / 2, monitorDip.Top, Math.Max(monitorDip.Top, monitorDip.Bottom - h));
                break;
            default: // Bottom : au-dessus de l'icône, centrée horizontalement sur l'icône.
                left = Clamp(iconCenterX - w / 2, monitorDip.Left, monitorDip.Right - w);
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
        if (max < min) return (min + max) / 2; // contenu plus large que l'écran : le centrer
        return Math.Min(Math.Max(value, min), max);
    }
}
