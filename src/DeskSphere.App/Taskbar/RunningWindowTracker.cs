using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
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
    };
    /// <summary>Titres de fenêtre à ne jamais afficher comme bouton de barre des tâches.</summary>
    private static readonly HashSet<string> ExcludedTitles = new(StringComparer.OrdinalIgnoreCase)
    {
        "DWM Notification Window", // Fenêtre système DWM (gestionnaire de compositeur), pas une application utilisateur.
    };

    private static readonly Dictionary<string, ImageSource?> IconCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<long> LoggedIncludedOwnHwds = new();
    /// <summary>Handle de la fenêtre principale à exposer comme bouton running (0 = aucune).</summary>
    private static IntPtr includedOwnWindowHwnd;

    /// <summary>Levée quand la fenêtre principale enregistrée est restaurée depuis minimisée.</summary>
    public static event Action? OwnWindowRestored;

    /// <summary>Définit la fenêtre principale (par handle) à inclure dans la barre des tâches.</summary>
    public static void SetIncludedOwnWindow(IntPtr hwnd) => includedOwnWindowHwnd = hwnd;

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
            string classNameStr = className.ToString();
            if (ExcludedClasses.Contains(classNameStr)) return true;

            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0) return true;
            // Exclure nos fenêtres internes (barre, réglages, flyouts, aperçus) mais garder
            // la fenêtre principale DeskSphere, identifiée par handle : WPF nomme les
            // fenêtres par un GUID de classe (HwndWrapper[DeskSphere.App;;...]), inutilisable
            // pour un filtre par nom. Si aucun handle n'est enregistré, aucune fenêtre
            // interne n'est exposée.
            bool isIncludedOwnWindow = includedOwnWindowHwnd != IntPtr.Zero
                && hwnd == includedOwnWindowHwnd;
            if ((int)pid == ownPid && !isIncludedOwnWindow) return true;

            var title = new StringBuilder(512);
            GetWindowText(hwnd, title, title.Capacity);
            string text = title.ToString().Trim();
            if (text.Length == 0) return true;
            if (ExcludedTitles.Contains(text)) return true;
            if (isIncludedOwnWindow && LoggedIncludedOwnHwds.Add(hwnd.ToInt64()))
                FileLog.Write("taskbar", $"Fenêtre DeskSphere principale incluse : hwnd={hwnd} title='{text}' minimized={isMinimized} visible={isVisible}");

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
        bool wasMinimized = IsIconic(hwnd);
        if (wasMinimized) ShowWindow(hwnd, SW_RESTORE);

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

        // Restauration de la fenêtre principale : WPF peut conserver IsVisible=false
        // après un ShowWindow(SW_RESTORE) externe ; on prévient l'app pour qu'elle
        // resynchronise sa visibilité et redessine.
        if (wasMinimized && hwnd == includedOwnWindowHwnd)
            OwnWindowRestored?.Invoke();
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
                // Préférer SHGetFileInfo avec SHGFI_LARGEICON (32×32) : ExtractAssociatedIcon
                // retourne souvent une icône 16×16 floue une fois étirée, ou rien du tout
                // pour les applis système modernes (UWP/WinUI3) de System32.
                result = ExtractIconViaShell(path);
                if (result is null)
                {
                    result = ExtractIconViaAssociated(path);
                }
            }
        }
        catch { result = null; }

        IconCache[path] = result;
        if (result is null)
            FileLog.Write("taskbar", $"Aucune icône extraite pour : {path}");
        return result;
    }

    private static ImageSource? ExtractIconViaShell(string path)
    {
        const uint SHGFI_ICON = 0x100;
        const uint SHGFI_LARGEICON = 0x0;
        const uint SHGFI_SMALLICON = 0x1;
        const uint SHGFI_USEFILEATTRIBUTES = 0x10;

        SHFILEINFO shfi = new();
        int cbFileInfo = System.Runtime.InteropServices.Marshal.SizeOf(shfi);
        IntPtr hImg = SHGetFileInfo(path, 0, ref shfi, (uint)cbFileInfo,
            SHGFI_ICON | SHGFI_LARGEICON | SHGFI_USEFILEATTRIBUTES);
        if (hImg == IntPtr.Zero || shfi.hIcon == IntPtr.Zero) return null;
        try
        {
            using var icon = System.Drawing.Icon.FromHandle(shfi.hIcon);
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
            return image;
        }
        finally
        {
            DestroyIcon(shfi.hIcon);
        }
    }

    private static ImageSource? ExtractIconViaAssociated(string path)
    {
        using var icon = System.Drawing.Icon.ExtractAssociatedIcon(path);
        if (icon is null) return null;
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
        return image;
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
    private const int GWL_STYLE = -16;
    private const uint WS_EX_TOOLWINDOW = 0x00000080;
    private const uint WS_EX_NOACTIVATE = 0x08000000;
    private const uint WS_EX_APPWINDOW = 0x00040000;

    /// <summary>Classes des fenêtres système Windows 11 du panneau Quick Settings / Action Center.</summary>
    private static readonly string[] QuickSettingsClasses =
    {
        "Windows.UI.Core.CoreWindow",
        "Windows.UI.Core.CoreWindow.Win16",
        "ApplicationFrameWindow",
    };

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

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfo(string pszPath, uint dwFileAttributes, ref SHFILEINFO psfi, uint cbFileInfo, uint uFlags);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEINFO
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string szTypeName;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);

    // ========================================================================
    // Détection du panneau Quick Settings (Windows 11)
    // ========================================================================

/// <summary>
    /// Vrai si le panneau Quick Settings (Action Center) de Windows 11 est actuellement
    /// ouvert et visible. On cherche d'abord une ApplicationFrameWindow (conteneur
    /// du QS sur Win11), puis un CoreWindow en excluant le clavier tactile.
    /// On complète par une vérification du texte de fenêtre pour couvrir les cas
    /// où la classe n'est pas détectée correctement.
    /// </summary>
    public static bool IsQuickSettingsOpen()
    {
        bool found = false;
        int qsTextCount = 0;

        // 1. ApplicationFrameWindow (conteneur du Quick Settings sur Windows 11)
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd)) return true;
            if (!IsWindow(hwnd)) return true;
            string cls = GetClassOf(hwnd);
            string text = GetWindowText(hwnd, 512);
            if (cls.StartsWith("ApplicationFrameWindow", StringComparison.OrdinalIgnoreCase) && !IsTouchKeyboardText(text))
            {
                // Vérifier aussi par texte au cas où
                var lowerText = text.ToLowerInvariant();
                if (lowerText.Contains("quick") || lowerText.Contains("settings") || lowerText.Contains("actioncenter") || lowerText.Contains("quicksettings"))
                {
                    found = true;
                    return false;
                }
                // Sinon tout de même considérer ApplicationFrameWindow comme candidat
                qsTextCount++;
            }
            return true;
        }, IntPtr.Zero);
        if (found) return true;

        // 2. Fallback CoreWindow (en excluant le clavier tactile)
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd)) return true;
            if (!IsWindow(hwnd)) return true;
            string cls = GetClassOf(hwnd);
            string text = GetWindowText(hwnd, 512);
            if (cls.StartsWith("Windows.UI.Core", StringComparison.OrdinalIgnoreCase) && !IsTouchKeyboardText(text))
            {
                var lowerText = text.ToLowerInvariant();
                if (lowerText.Contains("quick") || lowerText.Contains("settings") || lowerText.Contains("actioncenter") || lowerText.Contains("quicksettings"))
                {
                    found = true;
                    return false;
                }
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    /// <summary>
    /// Énumère les fenêtres visibles et logue leur classe/titre pour diagnostic
    /// (utile pour identifier la fenêtre du panneau Quick Settings).
    /// </summary>
    public static int LogVisibleWindows()
    {
        int count = 0;
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd)) return true;
            if (!IsWindow(hwnd)) return true;
            count++;
            string cls = GetClassOf(hwnd);
            string text = GetWindowText(hwnd, 512);
            FileLog.Write("taskbar", $"[{count}] class='{cls}' text='{text}'");
            return true;
        }, IntPtr.Zero);
        return count;
    }

    public static string GetClassOfPublic(IntPtr hwnd) => GetClassOf(hwnd);

    public static bool IsQuickSettingsClassPublic(string className) => IsQuickSettingsClass(className);

    /// <summary>
    /// Tente de fermer le panneau Quick Settings par UI Automation (recherche dans
    /// l'arbre UI complet). Cible l'élément dont le ClassName ou le Name contient
    /// 'Quick Settings', 'QuickSettings', 'Action Center' ou 'ActionCenter'.
    /// Retourne true si la fermeture a été initiée.
    /// </summary>
    private static bool CloseQuickSettingsViaUia()
    {
        try
        {
            var root = AutomationElement.RootElement;
            if (root == null) return false;

            // 1. Chercher d'abord par ClassName ControlCenterWindow (la vraie classe QS Win11)
            var element = root.FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ClassNameProperty, "ControlCenterWindow"));

            // 2. Si non trouvé, chercher par Name contenant Quick Settings / Action Center
            if (element == null)
            {
                var all = root.FindAll(TreeScope.Descendants, Condition.TrueCondition);
                foreach (AutomationElement child in all)
                {
                    var childName = child.Current.Name as string;
                    if (childName != null && (childName.Contains("Quick Settings") ||
                                              childName.Contains("QuickSettings") ||
                                              childName.Contains("Action Center") ||
                                              childName.Contains("ActionCenter")))
                    {
                        element = child;
                        break;
                    }
                }
            }

            if (element == null) return false;

            // 3. Vérifier que ce n'est pas le clavier tactile
            var name = element.Current.Name;
            var cls = element.Current.ClassName;
            var lowerName = (name ?? "").ToLowerInvariant();
            var lowerCls = (cls ?? "").ToLowerInvariant();

            if (lowerName.Contains("clavier") || lowerName.Contains("entrée") ||
                lowerCls.Contains("clavier") || lowerCls.Contains("entrée"))
            {
                FileLog.Write("taskbar", "QS close: ignoré clavier tactile détecté via UIA");
                return false;
            }

            // 4. Essayer de fermer via WindowPattern
            var windowPattern = element.GetCurrentPattern(WindowPattern.Pattern) as WindowPattern;
            if (windowPattern != null)
            {
                windowPattern.Close();
                FileLog.Write("taskbar", $"QS close: fermeture via UIA (WindowPattern) - Class='{cls}' Name='{name}'");
                return true;
            }

            // 5. Fallback : SendMessage WM_SYSCOMMAND sur l'hwnd UIA
            var h = element.Current.NativeWindowHandle;
            if (h != IntPtr.Zero)
            {
                const uint SC_CLOSE = 0xF0F0;
                SendMessage(h, 0x0112, (IntPtr)SC_CLOSE, IntPtr.Zero);
                FileLog.Write("taskbar", $"QS close: WM_SYSCOMMAND sur hwnd={h}");
                return true;
            }
        }
        catch (Exception ex)
        {
            FileLog.Write("taskbar", $"QS close: UIA erreur : {ex.Message}");
        }
        return false;
    }

    /// <summary>
    /// Tente de fermer la fenêtre Quick Settings par énumération Win32 (EnumWindows).
    /// Retourne true si une fenêtre a été fermée.
    /// </summary>
    private static bool CloseQuickSettingsViaWin32()
    {
        bool closed = false;
        const int SW_HIDE = 0;
        const uint SC_CLOSE = 0xF0F0; // System command for close

        // 0. Cible prioritaire : ControlCenterWindow (la classe réelle du panneau QS Win11)
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd)) return true;
            if (!IsWindow(hwnd)) return true;
            string cls = GetClassOf(hwnd);
            if (cls.Equals("ControlCenterWindow", StringComparison.OrdinalIgnoreCase))
            {
                FileLog.Write("taskbar", $"QS close: tentative fermeture ControlCenterWindow class='{cls}'");
                SendMessage(hwnd, 0x0112, (IntPtr)SC_CLOSE, IntPtr.Zero); // WM_SYSCOMMAND
                ShowWindow(hwnd, SW_HIDE);
                closed = true;
                return false;
            }
            return true;
        }, IntPtr.Zero);
        if (closed) return true;

        // 1. CoreWindow (en excluant le clavier tactile)
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd)) return true;
            if (!IsWindow(hwnd)) return true;
            string cls = GetClassOf(hwnd);
            string text = GetWindowText(hwnd, 512);
            if (cls.StartsWith("Windows.UI.Core", StringComparison.OrdinalIgnoreCase) && !IsTouchKeyboardText(text))
            {
                FileLog.Write("taskbar", $"QS close: tentative fermeture CoreWindow class='{cls}' text='{text}'");
                SendMessage(hwnd, 0x0112, (IntPtr)SC_CLOSE, IntPtr.Zero);
                ShowWindow(hwnd, SW_HIDE);
                closed = true;
                return false;
            }
            return true;
        }, IntPtr.Zero);
        if (closed) return true;

        // 2. ApplicationFrameWindow (conteneur du Quick Settings sur Win11)
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd)) return true;
            if (!IsWindow(hwnd)) return true;
            string cls = GetClassOf(hwnd);
            string text = GetWindowText(hwnd, 512);
            if (cls.StartsWith("ApplicationFrameWindow", StringComparison.OrdinalIgnoreCase) && !IsTouchKeyboardText(text))
            {
                FileLog.Write("taskbar", $"QS close: tentative fermeture ApplicationFrameWindow class='{cls}' text='{text}'");
                SendMessage(hwnd, 0x0112, (IntPtr)SC_CLOSE, IntPtr.Zero); // WM_SYSCOMMAND
                ShowWindow(hwnd, SW_HIDE);
                closed = true;
                return false;
            }
            return true;
        }, IntPtr.Zero);
        return closed;
    }

    /// <summary>
    /// Tente de fermer la fenêtre Quick Settings. Priorité : UI Automation, puis Win32.
    /// </summary>
    public static bool CloseQuickSettingsWindow()
    {
        // 1. Essayer d'abord par UI Automation (peut trouver fenêtres enfants, non top-level)
        if (CloseQuickSettingsViaUia()) return true;

        // 2. Fallback : énumération Win32 des fenêtres top-level
        return CloseQuickSettingsViaWin32();
    }

    /// <summary>
    /// Log toutes les fenêtres visibles candidates pour diagnostic (appelé au clic QS).
    /// </summary>
    public static void LogQuickSettingsCandidates()
    {
        int count = 0;
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd)) return true;
            if (!IsWindow(hwnd)) return true;
            count++;
            string cls = GetClassOf(hwnd);
            string text = GetWindowText(hwnd, 512);
            FileLog.Write("taskbar", $"[All {count}] class='{cls}' text='{text}' hwnd={hwnd}");
            return true;
        }, IntPtr.Zero);
    }

    /// <summary>
    /// Retourne true si le texte de la fenêtre correspond au clavier tactile /
    /// expérience d'entrée Windows (qui utilise aussi Windows.UI.Core.CoreWindow
    /// mais n'est pas le panneau Quick Settings). Robuste aux apostrophes
    /// typographiques (U+2019) vs droites (U+0027).
    /// </summary>
    private static bool IsTouchKeyboardText(string text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        var lower = text.ToLowerInvariant();
        // Remplace les apostrophes typographiques par des apostrophes droites
        // pour éviter les problèmes de correspondance.
        string normalized = lower.Replace('\u2019', '\'').Replace('\u2018', '\'');
        return normalized.Contains("entrée") ||
               normalized.Contains("entree") ||
               normalized.Contains("input") ||
               normalized.Contains("tactile") ||
               normalized.Contains("keyboard") ||
               normalized.Contains("clavier");
    }

    private static string GetClassOf(IntPtr hwnd)
    {
        var sb = new StringBuilder(256);
        GetClassName(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    private static bool IsQuickSettingsClass(string className)
    {
        if (string.IsNullOrEmpty(className)) return false;
        // Windows 11 : le panneau Quick Settings / Action Center est géré par
        // une fenêtre de classe ControlCenterWindow (processus ShellHost).
        // On accepte aussi les classes connues antérieures pour couvrir d'autres builds.
        return className.StartsWith("Windows.UI.Core", StringComparison.OrdinalIgnoreCase) ||
               className.StartsWith("ApplicationFrameWindow", StringComparison.OrdinalIgnoreCase) ||
               className.Equals("QuickSettings", StringComparison.OrdinalIgnoreCase) ||
               className.Equals("SystemSettings", StringComparison.OrdinalIgnoreCase) ||
               className.Equals("ControlCenterWindow", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Énumère les fenêtres visibles et logue leur classe pour diagnostic.</summary>
    public static int LogVisibleWindowClasses()
    {
        int count = 0;
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd)) return true;
            if (!IsWindow(hwnd)) return true;
            count++;
            FileLog.Write("taskbar", $"[{count}] class='{GetClassOf(hwnd)}' text='{GetWindowText(hwnd, 512)}'");
            return true;
        }, IntPtr.Zero);
        return count;
    }

    private static string GetWindowText(IntPtr hwnd, int max)
    {
        var sb = new StringBuilder(max);
        GetWindowText(hwnd, sb, max);
        return sb.ToString();
    }
}
