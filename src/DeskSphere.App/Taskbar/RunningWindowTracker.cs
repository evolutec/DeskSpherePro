using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DeskSphere.Core;

namespace DeskSphere.App.Taskbar;

/// <summary>Une fenêtre applicative énumérée pour la barre des tâches custom.</summary>
public sealed record RunningWindow(IntPtr Handle, string Title, string? IconPath, int ProcessId);

/// <summary>
/// Énumération Win32 des fenêtres de premier plan (visibles, titrées, hors processus
/// courant et hors fenêtres shell) et activation au clic. L'icône vient de l'exécutable
/// du processus propriétaire (ExtractAssociatedIcon), mise en cache par chemin.
/// </summary>
public static class RunningWindowTracker
{
    private static readonly Lazy<IVirtualDesktopManagerPublic?> VirtualDesktopManager = new(CreateVirtualDesktopManager);

    private static readonly HashSet<string> ExcludedClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd",
        "Windows.UI.Core.CoreWindow", "DVshellWindow", "NotifyIconOverflowWindow",
        "CustomTaskbarWindow", // Notre barre des tâches custom (1 par moniteur)
        "MainWindow",          // Fenêtre de réglages DeskSphere
        "WidgetWindow",        // Fenêtre principale DeskSphere (widget)
    };
    /// <summary>Titres de fenêtre à ne jamais afficher comme bouton de barre des tâches.</summary>
    private static readonly HashSet<string> ExcludedTitles = new(StringComparer.OrdinalIgnoreCase)
    {
        "DWM Notification Window", // Fenêtre système DWM (gestionnaire de compositeur), pas une application utilisateur.
    };

    private static readonly Dictionary<string, ImageSource?> IconCache = new(StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<RunningWindow> Refresh()
    {
        var result = new List<RunningWindow>();
        int ownPid = Environment.ProcessId;
        EnumWindows((hwnd, _) =>
        {
            // Fenêtres minimisées (IsIconic) ne sont PAS IsWindowVisible, mais on veut les inclure.
            // Fenêtres sur un autre bureau virtuel sont cloaked (DWMWA_CLOAKED) - on les exclut.
            bool isMinimized = IsIconic(hwnd);
            bool isVisible = IsWindowVisible(hwnd);
            if (!isVisible && !isMinimized) return true;

            // Une fenêtre minimisée sur un autre bureau peut elle aussi être cloaked.
            // Vérifier son bureau via l'API publique plutôt que de déduire le bureau
            // courant de son état minimisé/cloaked.
            bool? isOnCurrentDesktop = IsOnCurrentVirtualDesktop(hwnd);
            if (isOnCurrentDesktop == false) return true;

            // Exclure les tool windows (fenêtres sans bouton dans la barre, ex: tooltips, popups)
            int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
            if ((exStyle & WS_EX_TOOLWINDOW) != 0) return true;
            if ((exStyle & WS_EX_NOACTIVATE) != 0) return true;

            // Fenêtres cloaked = sur un autre bureau virtuel (ou en arrière-plan système) :
            // DWM n'y compose aucune miniature (aperçu noir/vide, ex. Chrome sur un autre bureau).
            // Comme la barre native, on ne montre que les fenêtres du bureau courant.
            // MAIS on garde les fenêtres minimisées (IsIconic) : elles sont cloaked mais on
            // veut les afficher dans la barre pour permettre l'aperçu via le cache.
            if (DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
            {
                if (!isMinimized) return true; // Cloaked pour une autre raison : DWM ne peut pas l'afficher.
                // Fenêtre réduite sur le bureau courant : la garder pour l'icône/cache d'aperçu.
            }
            if (GetWindowTextLength(hwnd) <= 0) return true;

            var className = new StringBuilder(256);
            GetClassName(hwnd, className, className.Capacity);
            if (ExcludedClasses.Contains(className.ToString())) return true;

            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0 || (int)pid == ownPid) return true; // Exclure TOUTES nos fenêtres (barre, réglages, widget)

            var title = new StringBuilder(512);
            GetWindowText(hwnd, title, title.Capacity);
            string text = title.ToString().Trim();
            if (text.Length == 0) return true;
            if (ExcludedTitles.Contains(text)) return true;

            string? iconPath = null;
            try
            {
                using var process = Process.GetProcessById((int)pid);
                iconPath = process.MainModule?.FileName;
            }
            catch { /* processus protégé/transitoire : fenêtre sans icône associée */ }

            result.Add(new RunningWindow(hwnd, text, iconPath, (int)pid));
            return true;
        }, IntPtr.Zero);
        return result;
    }

    /// <summary>Ramène la fenêtre au premier plan (détour AttachThreadInput, requis entre processus).</summary>
    public static void Activate(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd)) return;
        if (IsIconic(hwnd)) ShowWindow(hwnd, SW_RESTORE);

        uint foregroundThread = GetWindowThreadProcessId(GetForegroundWindow(), out _);
        uint currentThread = GetCurrentThreadId();
        bool attached = foregroundThread != currentThread &&
                        AttachThreadInput(currentThread, foregroundThread, true);
        try
        {
            BringWindowToTop(hwnd);
            SetForegroundWindow(hwnd);
        }
        finally
        {
            if (attached) AttachThreadInput(currentThread, foregroundThread, false);
        }
    }

    public static IntPtr GetForegroundWindowHandle() => GetForegroundWindow();

    /// <summary>Toggle Windows 11 : si la fenêtre est réduite, la restaurer ; si visible (restaurée ou maximisée), la minimiser.</summary>
    public static void ActivateOrMinimize(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd)) return;
        if (IsIconic(hwnd)) Activate(hwnd);      // réduite → restaurer/agrandir
        else Minimize(hwnd);                      // visible → minimiser
    }

    public static void Minimize(IntPtr hwnd)
    {
        if (hwnd != IntPtr.Zero && IsWindow(hwnd)) ShowWindow(hwnd, SW_MINIMIZE);
    }

    /// <summary>Ferme la fenêtre via WM_CLOSE (l'application peut encore refuser/annuler proprement).</summary>
    public static void CloseWindow(IntPtr hwnd)
    {
        if (hwnd != IntPtr.Zero && IsWindow(hwnd)) PostMessage(hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
    }

    /// <summary>Chemin absolu normalisé (comparaisons épinglé/fenêtre insensibles à la casse et aux séparateurs).</summary>
    public static string NormalizePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        try { return Path.GetFullPath(path.Trim()).TrimEnd('\\', '/'); }
        catch { return path.Trim(); }
    }

    /// <summary>Icône du fichier (exécutable) convertie en ImageSource WPF gelée, en cache par chemin.</summary>
    public static ImageSource? GetIcon(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        if (IconCache.TryGetValue(path, out var cached)) return cached;

        ImageSource? result = null;
        try
        {
            if (File.Exists(path))
            {
                using var icon = System.Drawing.Icon.ExtractAssociatedIcon(path);
                if (icon is not null)
                {
                    using var bmp = icon.ToBitmap();
                    using var ms = new MemoryStream();
                    bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                    ms.Position = 0;
                    var image = new BitmapImage();
                    image.BeginInit();
                    image.CacheOption = BitmapCacheOption.OnLoad;
                    image.StreamSource = ms;
                    image.EndInit();
                    image.Freeze();
                    result = image;
                }
            }
        }
        catch { result = null; }

        IconCache[path] = result;
        return result;
    }

    private static IVirtualDesktopManagerPublic? CreateVirtualDesktopManager()
    {
        try
        {
            var type = Type.GetTypeFromCLSID(new Guid("AA509086-5CA9-4C25-8F95-589D3C07B48A"), throwOnError: false);
            return type is null ? null : (IVirtualDesktopManagerPublic?)Activator.CreateInstance(type);
        }
        catch (Exception ex)
        {
            FileLog.Write("taskbar", $"IVirtualDesktopManager indisponible : {ex.Message}");
            return null;
        }
    }

    private static bool? IsOnCurrentVirtualDesktop(IntPtr hwnd)
    {
        try
        {
            var manager = VirtualDesktopManager.Value;
            if (manager is null) return null;
            int hr = manager.IsWindowOnCurrentVirtualDesktop(hwnd, out bool isOnCurrentDesktop);
            return hr >= 0 ? isOnCurrentDesktop : null;
        }
        catch (Exception ex)
        {
            FileLog.Write("taskbar", $"Vérification bureau virtuel échouée pour 0x{hwnd.ToInt64():X} : {ex.Message}");
            return null;
        }
    }

    [ComImport]
    [Guid("A5CD92FF-29BE-454C-8D04-D82879FB3F1B")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IVirtualDesktopManagerPublic
    {
        [PreserveSig]
        int IsWindowOnCurrentVirtualDesktop(IntPtr topLevelWindow, [MarshalAs(UnmanagedType.Bool)] out bool onCurrentDesktop);
    }

    private const int SW_RESTORE = 9;
    private const int SW_MINIMIZE = 6;
    private const uint WM_CLOSE = 0x0010;
    private const int DWMWA_CLOAKED = 14;
    private const int GWL_EXSTYLE = -20;
    private const uint WS_EX_TOOLWINDOW = 0x00000080;
    private const uint WS_EX_NOACTIVATE = 0x08000000;

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int maxCount);

    [DllImport("user32.dll")]
    private static extern int GetWindowTextLength(IntPtr hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, StringBuilder className, int maxCount);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hwnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hwnd, int command);

    [DllImport("user32.dll")]
    private static extern bool BringWindowToTop(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool attach);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);
}
