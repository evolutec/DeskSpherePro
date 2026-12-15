using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;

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
    private static readonly HashSet<string> ExcludedClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd",
        "Windows.UI.Core.CoreWindow", "DVshellWindow", "NotifyIconOverflowWindow",
    };

    private static readonly Dictionary<string, ImageSource?> IconCache = new(StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<RunningWindow> Refresh()
    {
        var result = new List<RunningWindow>();
        int ownPid = Environment.ProcessId;
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd)) return true;
            // Fenêtres cloaked = sur un autre bureau virtuel (ou en arrière-plan système) :
            // DWM n'y compose aucune miniature (aperçu noir/vide, ex. Chrome sur un autre bureau).
            // Comme la barre native, on ne montre que les fenêtres du bureau courant.
            if (DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return true;
            if (GetWindowTextLength(hwnd) <= 0) return true;
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0 || (int)pid == ownPid) return true;

            var className = new StringBuilder(256);
            GetClassName(hwnd, className, className.Capacity);
            if (ExcludedClasses.Contains(className.ToString())) return true;

            var title = new StringBuilder(512);
            GetWindowText(hwnd, title, title.Capacity);
            string text = title.ToString().Trim();
            if (text.Length == 0) return true;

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

    /// <summary>Comportement type Windows 11 : active la fenêtre, ou la réduit si elle est déjà au premier plan.</summary>
    public static void ActivateOrMinimize(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd)) return;
        if (GetForegroundWindow() == hwnd) Minimize(hwnd);
        else Activate(hwnd);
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

    private const int SW_RESTORE = 9;
    private const int SW_MINIMIZE = 6;
    private const uint WM_CLOSE = 0x0010;
    private const int DWMWA_CLOAKED = 14;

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
