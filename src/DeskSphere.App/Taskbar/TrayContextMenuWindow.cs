using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using DeskSphere.App.Localization;
using DeskSphere.Core;
using DeskSphere.Core.Taskbar;

namespace DeskSphere.App.Taskbar;

/// <summary>
/// Menu contextuel WPF pour l'icône de zone de notification : positionné comme les
/// flyouts de la barre (au-dessus/en-dessous/à côté de la barre custom), jamais le
/// menu natif WinForms. Une seule instance réutilisable, contenu reconstruit à chaque ouverture.
/// </summary>
public sealed class TrayContextMenuWindow : Window, IDisposable
{
    private readonly StackPanel _panel = new();
    private readonly DispatcherTimer _hideTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private bool _disposed;
    private Point _lastMousePos;

    public TrayContextMenuWindow()
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Focusable = false;
        MouseEnter += (_, _) => _hideTimer.Stop();
        MouseLeave += (_, _) => { _hideTimer.Stop(); _hideTimer.Start(); };
        _hideTimer.Tick += (_, _) => { _hideTimer.Stop(); HideMenu(); };
        Closed += (_, _) => _hideTimer.Stop();

        var card = new Border
        {
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(50, 255, 255, 255)),
            Background = new SolidColorBrush(Color.FromArgb(245, 32, 37, 48)),
            Padding = new Thickness(8, 6, 8, 6),
            Child = _panel,
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                Color = Colors.Black,
                Direction = 270,
                ShadowDepth = 4,
                BlurRadius = 12,
                Opacity = 0.3
            }
        };
        Content = card;
    }

    /// <summary>
    /// Affiche le menu contextuel près de la barre custom (position du curseur en DIP),
    /// du côté opposé au bord ancré de la barre, borné au moniteur (rectangle écran en DIP).
    /// </summary>
    public void ShowAtMouse(Point mouseDip, TaskbarPosition barPosition, Rect monitorDip,
        Func<IReadOnlyList<DesktopProfile>> profiles, Action<DesktopProfile> switchTo,
        Action showWindow, Action exitApp)
    {
        _lastMousePos = mouseDip;
        _hideTimer.Stop();
        _panel.Children.Clear();

        // Construire le menu (même structure que l'ancien ContextMenuStrip WinForms)
        AddMenuItem(Loc.Get("Tray_Open"), "🏠", showWindow);

        var profilesList = profiles();
        if (profilesList.Count > 0)
        {
            var switchHeader = new TextBlock { Text = Loc.Get("Tray_SwitchToProfile"), Foreground = Brushes.White, FontWeight = FontWeights.Medium, Margin = new Thickness(8, 8, 8, 2) };
            _panel.Children.Add(switchHeader);
            foreach (var profile in profilesList)
            {
                var captured = profile;
                AddMenuItem(captured.Name, "🖥️", () => switchTo(captured));
            }
        }

        _panel.Children.Add(new Separator { Margin = new Thickness(4, 4, 4, 4), Background = new SolidColorBrush(Color.FromArgb(50, 255, 255, 255)) });
        AddMenuItem(Loc.Get("Tray_Quit"), "❌", exitApp, isDanger: true);

        if (!IsVisible) Show();
        UpdateLayout();

        double w = ActualWidth;
        double h = ActualHeight;
        double left, top;

        // Positionner près de la souris, mais du côté "extérieur" de la barre
        switch (barPosition)
        {
            case TaskbarPosition.Top:
                // Barre en haut : menu en dessous de la barre (souris au-dessus)
                left = Clamp(mouseDip.X - w / 2, monitorDip.Left, monitorDip.Right - w);
                top = Clamp(mouseDip.Y + 10, monitorDip.Top, Math.Max(monitorDip.Top, monitorDip.Bottom - h));
                break;
            case TaskbarPosition.Bottom:
                // Barre en bas : menu au-dessus de la barre (souris en dessous)
                left = Clamp(mouseDip.X - w / 2, monitorDip.Left, monitorDip.Right - w);
                top = Clamp(mouseDip.Y - h - 10, monitorDip.Top, Math.Max(monitorDip.Top, monitorDip.Bottom - h));
                break;
            case TaskbarPosition.Left:
                // Barre à gauche : menu à droite
                left = Clamp(mouseDip.X + 10, monitorDip.Left, Math.Max(monitorDip.Left, monitorDip.Right - w));
                top = Clamp(mouseDip.Y - h / 2, monitorDip.Top, monitorDip.Bottom - h);
                break;
            case TaskbarPosition.Right:
                // Barre à droite : menu à gauche
                left = Clamp(mouseDip.X - w - 10, monitorDip.Left, Math.Max(monitorDip.Left, monitorDip.Right - w));
                top = Clamp(mouseDip.Y - h / 2, monitorDip.Top, monitorDip.Bottom - h);
                break;
            default:
                left = Clamp(mouseDip.X - w / 2, monitorDip.Left, monitorDip.Right - w);
                top = Clamp(mouseDip.Y - h - 10, monitorDip.Top, Math.Max(monitorDip.Top, monitorDip.Bottom - h));
                break;
        }

        Left = left;
        Top = top;
    }

    private void AddMenuItem(string text, string icon, Action action, bool isDanger = false)
    {
        var btn = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children =
                {
                    new TextBlock { Text = icon, FontSize = 14, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = text, FontSize = 13, Foreground = isDanger ? new SolidColorBrush(Color.FromRgb(239, 68, 68)) : Brushes.White, VerticalAlignment = VerticalAlignment.Center }
                }
            },
            Padding = new Thickness(12, 8, 12, 8),
            Margin = new Thickness(4, 2, 4, 2),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Background = Brushes.Transparent,
            BorderBrush = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand,
            FontFamily = new FontFamily("Segoe UI"),
        };
        btn.Click += (_, _) =>
        {
            FileLog.Write("tray", $"Action menu sélectionnée : {text}");
            // Fermer d'abord la fenêtre topmost du menu, puis exécuter l'action.
            // Sinon le menu peut garder le focus au-dessus de la fenêtre restaurée.
            HideMenu();
            Dispatcher.BeginInvoke(action, DispatcherPriority.Background);
        };
        btn.MouseEnter += (_, _) => btn.Background = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255));
        btn.MouseLeave += (_, _) => btn.Background = Brushes.Transparent;
        _panel.Children.Add(btn);
    }

    public void HideMenu()
    {
        _hideTimer.Stop();
        try { Hide(); } catch { /* fenêtre déjà fermée */ }
    }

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
