using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Automation;
using DeskSphere.Core;
using DeskSphere.Core.Taskbar;

namespace DeskSphere.App.Taskbar;

/// <summary>
/// Bouton de zone de notification natif localisé via UI Automation : sur Windows 11,
/// la barre Explorer est une île XAML (DesktopWindowContentBridge) dont les boutons
/// système (icônes cachées, réseau, volume, batterie, horloge…) sont exposés comme
/// éléments `SystemTray.*`. Le rect physique du bouton sert de source aux miniatures
/// DWM de la barre DeskSphere ; l'activation se fait par pattern Invoke/Toggle.
/// </summary>
public sealed record TrayButtonInfo(string Name, string ClassName, PixelRect PhysicalRect, PixelRect SourceRectRelative, IntPtr SourceHandle, string? ExecutablePath = null, int? IsPromoted = null)
{
    /// <summary>L'icône vient uniquement du registre (pas de bouton UIA trouvé) : pas de capture DWM possible, clic par repli synthétique.</summary>
    public bool IsRegistryOnly { get; init; }

    /// <summary>Bouton issu de la fenêtre de débordement (icônes cachées), pas de la barre visible.</summary>
    public bool IsOverflow { get; init; }

    /// <summary>PNG IconSnapshot registre, quand l'icône ne vient que du registre (sinon capture/PrintWindow dégradée).</summary>
    public byte[]? IconSnapshot { get; init; }
}

/// <summary>Localisation et invocation des boutons tray natifs, par moniteur.</summary>
public static class NativeTrayService
{
    private static readonly Lazy<RegistryTrayService> _registry = new(() => new RegistryTrayService());

    private sealed record LocatedButton(TrayButtonInfo Info, AutomationElement Element);

    /// <summary>Boutons tray visibles du moniteur (hors horloge et « afficher le bureau »).</summary>
    public static IReadOnlyList<TrayButtonInfo> GetButtons(PixelRect monitorPx)
    {
        return QueryButtons(monitorPx, includeClock: false).Select(b => b.Info).ToList();
    }

    /// <summary>Boutons tray du registre (complément à l'UIA pour les icônes de débordement non trouvées).</summary>
    public static IReadOnlyList<TrayButtonInfo> GetRegistryButtons()
    {
        try
        {
            return _registry.Value.Enumerate()
                .Select(i => new TrayButtonInfo(
                    i.DisplayName,
                    "SystemTray.RegistryOnly",
                    default,
                    default,
                    IntPtr.Zero,
                    i.ExecutablePath,
                    i.IsPromoted)
                {
                    IsRegistryOnly = true,
                    IconSnapshot = i.IconSnapshot
                })
                .ToList();
        }
        catch (Exception ex)
        {
            FileLog.Write("taskbar", $"Boutons registre tray échoués : {ex.Message}");
            return new List<TrayButtonInfo>();
        }
    }

    /// <summary>Vérifie si le registre contient des données de zone de notification.</summary>
    public static bool HasRegistryTrayData() => _registry.Value.HasData();

    /// <summary>Active le bouton (Invoke, sinon Toggle). Retourne false si aucun pattern n'est disponible.</summary>
    public static bool Invoke(TrayButtonInfo button, PixelRect monitorPx)
    {
        var fresh = QueryButtons(monitorPx, includeClock: false);
        LocatedButton? best = null;
        double bestDistance = double.MaxValue;
        int targetCenterX = (button.PhysicalRect.Left + button.PhysicalRect.Right) / 2;
        int targetCenterY = (button.PhysicalRect.Top + button.PhysicalRect.Bottom) / 2;
        foreach (var candidate in fresh)
        {
            if (!string.Equals(candidate.Info.ClassName, button.ClassName, StringComparison.Ordinal))
            {
                if (!string.IsNullOrWhiteSpace(button.Name) &&
                    !string.Equals(candidate.Info.Name, button.Name, StringComparison.Ordinal))
                {
                    continue;
                }
            }
            int cx = (candidate.Info.PhysicalRect.Left + candidate.Info.PhysicalRect.Right) / 2;
            int cy = (candidate.Info.PhysicalRect.Top + candidate.Info.PhysicalRect.Bottom) / 2;
            double distance = Math.Abs(cx - targetCenterX) + Math.Abs(cy - targetCenterY);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = candidate;
            }
        }
        return best is not null && InvokeElement(best.Element);
    }

    /// <summary>Ouvre le centre de notifications/calendrier en activant le bouton horloge natif.</summary>
    public static bool InvokeClock(PixelRect monitorPx)
    {
        var clocks = QueryButtons(monitorPx, includeClock: true)
            .Where(b => LooksLikeClock(b.Info.Name));
        foreach (var clock in clocks)
        {
            if (InvokeElement(clock.Element)) return true;
        }
        return false;
    }

    /// <summary>Recherche un bouton tray par son nom (pont XAML + overflow) et l'active.
    /// Sert de repli pour les icônes registre-only dont on n'a pas de rect physique.</summary>
    public static bool InvokeByName(string name, PixelRect monitorPx)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        var all = QueryButtons(monitorPx, includeClock: false);
        foreach (var candidate in all)
        {
            if (string.Equals(candidate.Info.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                if (InvokeElement(candidate.Element)) return true;
            }
        }
        return false;
    }

    /// <summary>Aligne la bulle native des icônes cachées sur la barre DeskSphere.</summary>
    public static bool PositionOverflowWindow(PixelRect monitor, PixelRect bar, TaskbarPosition position)
    {
        IntPtr hwnd = FindOverflowWindow(monitor);
        if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out Rect rect)) return false;

        int width = Math.Max(1, rect.Right - rect.Left);
        int height = Math.Max(1, rect.Bottom - rect.Top);
        const int gap = 8;
        int left, top;
        switch (position)
        {
            case TaskbarPosition.Top:
                left = bar.Right - width;
                top = bar.Bottom + gap;
                break;
            case TaskbarPosition.Left:
                left = bar.Right + gap;
                top = bar.Bottom - height;
                break;
            case TaskbarPosition.Right:
                left = bar.Left - width - gap;
                top = bar.Bottom - height;
                break;
            default:
                left = bar.Right - width;
                top = bar.Top - height - gap;
                break;
        }

        left = Math.Clamp(left, monitor.Left, Math.Max(monitor.Left, monitor.Right - width));
        top = Math.Clamp(top, monitor.Top, Math.Max(monitor.Top, monitor.Bottom - height));
        bool moved = SetWindowPos(hwnd, HwndTopmost, left, top, width, height, SwpNoActivate | SwpShowWindow);
        if (moved)
            FileLog.Write("taskbar", $"Bulle d'icônes cachées alignée : ({left},{top}) {width}x{height}, barre={bar}");
        else
            FileLog.Write("taskbar", $"Alignement de la bulle d'icônes cachées refusé (erreur Win32 {Marshal.GetLastWin32Error()}) hwnd={hwnd}");
        return moved;
    }

    private static bool InvokeElement(AutomationElement element)
    {
        try
        {
            if (element.TryGetCurrentPattern(InvokePattern.Pattern, out object? invokePattern) &&
                invokePattern is InvokePattern invoke)
            {
                invoke.Invoke();
                return true;
            }
            if (element.TryGetCurrentPattern(TogglePattern.Pattern, out object? togglePattern) &&
                togglePattern is TogglePattern toggle)
            {
                toggle.Toggle();
                return true;
            }
        }
        catch { /* élément XAML reconstruit entre-temps : l'appelant retentera un repli */ }
        return false;
    }

    private static List<LocatedButton> QueryButtons(PixelRect monitorPx, bool includeClock)
    {
        var result = new List<LocatedButton>();
        IntPtr bridge = FindBridgeForMonitor(monitorPx, out PixelRect bridgeRect, out IntPtr trayWindow);
        if (bridge == IntPtr.Zero) return result;
        PixelRect trayRect = bridgeRect;
        if (GetWindowRect(trayWindow, out Rect trayBounds))
            trayRect = new PixelRect(trayBounds.Left, trayBounds.Top, trayBounds.Right, trayBounds.Bottom);

        AutomationElement root;
        try { root = AutomationElement.FromHandle(bridge); }
        catch { return result; }

        AutomationElementCollection descendants;
        try
        {
            descendants = root.FindAll(TreeScope.Descendants, Condition.TrueCondition);
        }
        catch { return result; }

        foreach (AutomationElement element in descendants)
        {
            try
            {
                var current = element.Current;
                if (current.ControlType != ControlType.Button) continue;
                string className = current.ClassName ?? "";
                if (!className.StartsWith("SystemTray.", StringComparison.Ordinal)) continue;
                if (className.Contains("ShowDesktop")) continue;

                string name = current.Name ?? "";
                bool clock = LooksLikeClock(name);
                if (clock && !includeClock) continue;
                if (!clock && includeClock && !LooksLikeClock(name)) continue;

                var bounds = current.BoundingRectangle;
                if (bounds.Width <= 0 || bounds.Height <= 0) continue;

                var physical = new PixelRect(
                    (int)Math.Round(bounds.X),
                    (int)Math.Round(bounds.Y),
                    (int)Math.Round(bounds.X + bounds.Width),
                    (int)Math.Round(bounds.Y + bounds.Height));
                var relative = RelativeTo(physical, trayRect);
                // Les boutons de groupe (réseau/volume/batterie fragmentés en un seul
                // bouton OmniButton sur certains builds) restent tels quels : le clic
                // tombe sur le fragment cliqué via le centre du rect.
                // Source DWM et clic synthétique = Shell_TrayWnd (top-level) : les
                // coordonnées doivent donc être relatives à sa fenêtre, pas à l'enfant XAML.
                result.Add(new LocatedButton(new TrayButtonInfo(name, className, physical, relative, trayWindow), element));
            }
            catch { /* élément disparu pendant l'énumération */ }
        }

        // Enumeration de la zone de notification hors écran (débordement) :
        // sur Windows 11, les icônes cachées/extra (Docker Desktop, pilotes graphiques,
        // etc.) vivent dans la fenêtre TopLevelWindowForOverflowXamlIsland, pas dans le
        // pont XAML visible. Les boutons y ont l'AutomationId « NotifyItemIcon ».
        IntPtr overflowWindow = FindOverflowWindow(monitorPx);
        if (overflowWindow != IntPtr.Zero)
        {
            try
            {
                var overflowRoot = AutomationElement.FromHandle(overflowWindow);
                AutomationElementCollection overflowDescendants = overflowRoot.FindAll(TreeScope.Descendants, Condition.TrueCondition);
                foreach (AutomationElement element in overflowDescendants)
                {
                    try
                    {
                        var current = element.Current;
                        if (current.ControlType != ControlType.Button) continue;
                        string className = current.ClassName ?? "";
                        // Les icônes de débordement (Docker Desktop, pilotes graphiques, etc.)
                        // ont l'AutomationId « NotifyItemIcon » dans la fenêtre
                        // TopLevelWindowForOverflowXamlIsland. Le className est
                        // SystemTray.NormalButton, on vérifie donc AutomationId.
                        if (current.AutomationId != "NotifyItemIcon") continue;

                        string name = current.Name ?? "";
                        var bounds = current.BoundingRectangle;
                        if (bounds.Width <= 0 || bounds.Height <= 0) continue;

                        var physical = new PixelRect(
                            (int)Math.Round(bounds.X),
                            (int)Math.Round(bounds.Y),
                            (int)Math.Round(bounds.X + bounds.Width),
                            (int)Math.Round(bounds.Y + bounds.Height));
                        PixelRect overflowRect = physical;
                        if (GetWindowRect(overflowWindow, out Rect overflowBounds))
                            overflowRect = new PixelRect(overflowBounds.Left, overflowBounds.Top, overflowBounds.Right, overflowBounds.Bottom);
                        var relative = RelativeTo(physical, overflowRect);
                        result.Add(new LocatedButton(new TrayButtonInfo(name, className, physical, relative, overflowWindow) { IsOverflow = true }, element));
                    }
                    catch { /* élément disparu pendant l'énumération */ }
                }
            }
            catch { /* fenêtre overflow introuvable via UIA */ }
        }

        result.Sort((a, b) =>
        {
            int byTop = a.Info.PhysicalRect.Top.CompareTo(b.Info.PhysicalRect.Top);
            return byTop != 0 ? byTop : a.Info.PhysicalRect.Left.CompareTo(b.Info.PhysicalRect.Left);
        });
        return result;
    }

    private static bool LooksLikeClock(string? name)
    {
        // « 16:52 », « Horloge 16:52\n15/12/2026 » (FR), « 4:52 PM » (EN)… :
        // une heure HH:MM n'importe où dans le nom suffit.
        return !string.IsNullOrWhiteSpace(name) && Regex.IsMatch(name, "\\d{1,2}:\\d{2}");
    }

    private static IntPtr FindBridgeForMonitor(PixelRect monitorPx, out PixelRect bridgeRect, out IntPtr trayWindow)
    {
        bridgeRect = default;
        trayWindow = IntPtr.Zero;
        IntPtr bestTray = IntPtr.Zero;
        long bestIntersection = -1;
        EnumWindows((hwnd, _) =>
        {
            var cls = new StringBuilder(128);
            GetClassName(hwnd, cls, cls.Capacity);
            string className = cls.ToString();
            if (className != "Shell_TrayWnd" && className != "Shell_SecondaryTrayWnd") return true;
            if (!GetWindowRect(hwnd, out Rect rect)) return true;
            long intersection = IntersectionArea(rect, monitorPx);
            if (intersection > bestIntersection)
            {
                bestIntersection = intersection;
                bestTray = hwnd;
            }
            return true;
        }, IntPtr.Zero);

        if (bestTray == IntPtr.Zero || bestIntersection <= 0) return IntPtr.Zero;
        trayWindow = bestTray;

        IntPtr bridge = IntPtr.Zero;
        EnumChildWindows(bestTray, (hwnd, _) =>
        {
            if (bridge != IntPtr.Zero) return false;
            var cls = new StringBuilder(256);
            GetClassName(hwnd, cls, cls.Capacity);
            if (cls.ToString().Contains("DesktopWindowContentBridge")) bridge = hwnd;
            return bridge == IntPtr.Zero;
        }, IntPtr.Zero);

        if (bridge != IntPtr.Zero && GetWindowRect(bridge, out Rect bridgeWinRect))
        {
            bridgeRect = new PixelRect(bridgeWinRect.Left, bridgeWinRect.Top, bridgeWinRect.Right, bridgeWinRect.Bottom);
        }
        return bridge;
    }

    /// <summary>Trouve la fenêtre de débordement de la zone de notification (Win11).</summary>
    private static IntPtr FindOverflowWindow(PixelRect monitorPx)
    {
        IntPtr found = IntPtr.Zero;
        long bestIntersection = -1;
        EnumWindows((hwnd, _) =>
        {
            var cls = new StringBuilder(128);
            GetClassName(hwnd, cls, cls.Capacity);
            string className = cls.ToString();
            // TopLevelWindowForOverflowXamlIsland est la fenêtre XAML hébergeant les
            // icônes cachées de la zone de notification sur Windows 11.
            if (!className.Contains("OverflowXamlIsland", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(className, "NotifyIconOverflowWindow", StringComparison.OrdinalIgnoreCase)) return true;
            if (!GetWindowRect(hwnd, out Rect rect)) return true;
            long intersection = IntersectionArea(rect, monitorPx);
            if (intersection > bestIntersection)
            {
                bestIntersection = intersection;
                found = hwnd;
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    private static long IntersectionArea(Rect rect, PixelRect monitor)
    {
        int left = Math.Max(rect.Left, monitor.Left);
        int top = Math.Max(rect.Top, monitor.Top);
        int right = Math.Min(rect.Right, monitor.Right);
        int bottom = Math.Min(rect.Bottom, monitor.Bottom);
        if (right <= left || bottom <= top) return 0;
        return (long)(right - left) * (bottom - top);
    }

    private static PixelRect RelativeTo(PixelRect rect, PixelRect origin) => new(
        rect.Left - origin.Left,
        rect.Top - origin.Top,
        rect.Right - origin.Left,
        rect.Bottom - origin.Top);

    private delegate bool EnumProc(IntPtr hwnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumProc callback, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(IntPtr parent, EnumProc callback, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, StringBuilder className, int maxCount);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);

    private static readonly IntPtr HwndTopmost = new(-1);
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpShowWindow = 0x0040;
}
