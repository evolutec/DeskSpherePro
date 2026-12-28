using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Threading;
using DeskSphere.Core;
using DeskSphere.Core.Taskbar;

namespace DeskSphere.App.Taskbar;

/// <summary>
/// Masquage de la barre des tâches native Windows 11 pendant que la barre
/// DeskSphere est active — réimplémentation propre, inspirée des idées des
/// mods Windhawk « disable taskbar per monitor » et « taskbar auto-hide when
/// maximized » (aucun code repris, licences GPL des mods respectées).
/// Techniques utilisées, toutes réversibles et sans modification du registre :
/// retrait de l'enregistrement AppBar natif (ABM_REMOVE), déplacement hors
/// écran et ShowWindow(SW_HIDE) sur Shell_TrayWnd / Shell_SecondaryTrayWnd ;
/// la restauration fait l'inverse (position d'origine, SW_SHOW,
/// ABM_NEW + ABM_SETPOS). Le SW_HIDE est indispensable : le déplacement seul
/// est écrasé en quelques dizaines de ms par l'animation d'auto-hide
/// d'Explorer dès que le curseur touche le bord (mesuré en direct), alors
/// qu'une fenêtre invisible n'est pas rendue quelle que soit sa rect et
/// qu'Explorer ne la réaffiche pas lors du slide-in. (Le cloak DWM,
/// DWMWA_CLOAKED, échoue cross-process sur Shell_TrayWnd : E_INVALIDARG.)
/// Un sondage régulier ré-applique l'état (Explorer ou
/// l'auto-hide natif peuvent réafficher la barre entre-temps) et sert au mode
/// « cachée quand une fenêtre est maximisée ».
/// </summary>
public sealed class NativeTaskbarHiderService : IDisposable
{
    private const uint DwmwaCloaked = 14;
    private const uint AbmNew = 0x00000000;
    private const uint AbmRemove = 0x00000001;
    private const uint AbmGetTaskbarPos = 0x00000005;
    private const uint AbmSetPos = 0x00000003;
    private const uint AbmGetState = 0x00000004;
    private const uint AbmSetState = 0x00000010;

    private const uint AbeLeft = 1;
    private const uint AbeTop = 0;
    private const uint AbeRight = 2;
    private const uint AbeBottom = 3;

    private const uint AbsAutohide = 0x00000001;

    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpHideWindow = 0x0080;
    private const uint SwpShowWindow = 0x0040;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoSize = 0x0001;

    private const int SwHide = 0;
    private const int SwShow = 5;

    /// <summary>
    /// Bord de l'AppBar custom (ABE_*) : détermine où pousser la barre native
    /// hors écran lors du masquage. Mis à jour par l'hôte à chaque changement
    /// de position de la barre custom (Bottom/Top/Left/Right).
    /// </summary>
    private uint _customTaskbarEdge = AbeBottom;

    private sealed class TrayState
    {
        public required IntPtr Handle { get; init; }
        public PixelRect Monitor { get; set; }
        public PixelRect OriginalRect { get; set; }
        public uint OriginalEdge { get; set; }
        public bool HasOriginal { get; set; }
        public bool Hidden { get; set; }
        public DateTime LastHideLogUtc { get; set; } = DateTime.MinValue;
    }

    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private readonly Dictionary<IntPtr, TrayState> _trays = new();
    private NativeTaskbarVisibility _mode = NativeTaskbarVisibility.Visible;
    private readonly List<PixelRect> _targetMonitors = new();

    private delegate void WinEventDelegate(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime);

    private bool _active;
    private bool _disposed;
    private string? _lastDiag;
    /// <summary>Délai avant le premier masquage : laisse la capture async des icônes tray se terminer sur la source encore visible.</summary>
    private DateTime _hideReadyAtUtc = DateTime.MinValue;
    private IntPtr _showHook = IntPtr.Zero;
    private readonly WinEventDelegate _winEventProc;

    /// <summary>Notifie l'hôte après un changement d'enregistrement AppBar natif (masquage/restauration).</summary>
    public event Action? AppBarStateChanged;

    public NativeTaskbarHiderService()
    {
        _winEventProc = WinEventCallback;
        _timer.Tick += (_, _) => Evaluate();
    }

    /// <summary>Active/met à jour le service : mode demandé, moniteurs porteurs de la barre DeskSphere.</summary>
    public void Apply(NativeTaskbarVisibility mode, IReadOnlyList<PixelRect> targetMonitors, bool active)
    {
        if (_disposed) return;
        // Le délai de capture tray ne s'arme qu'à la TRANSITION vers un mode de
        // masquage : réarmé à chaque Apply (toute modification de réglages :
        // drag d'icône, toggles…), il repoussait indéfiniment le masquage —
        // jusqu'à donner l'impression que « cacher ne fonctionne pas ».
        bool enteringHide = active && mode != NativeTaskbarVisibility.Visible
            && (!_active || _mode == NativeTaskbarVisibility.Visible);
        if (enteringHide)
            _hideReadyAtUtc = DateTime.UtcNow.AddMilliseconds(500);
        else if (!active || mode == NativeTaskbarVisibility.Visible)
            _hideReadyAtUtc = DateTime.MinValue;
        _mode = mode;
        _active = active;
        _targetMonitors.Clear();
        if (targetMonitors is not null) _targetMonitors.AddRange(targetMonitors);
        _lastDiag = null;
        FileLog.Write("taskbar", $"Hider.Apply mode={mode} actif={active} cibles={_targetMonitors.Count} premiere={(_targetMonitors.Count > 0 ? _targetMonitors[0].ToString() : "-")}");

        if (!active || mode == NativeTaskbarVisibility.Visible)
        {
            _timer.Stop();
            RemoveShowHook();
            RestoreAll();
            return;
        }

        EnsureShowHook();
        if (!_timer.IsEnabled) _timer.Start();
        Evaluate();
    }

    private void EnsureShowHook()
    {
        if (_showHook != IntPtr.Zero || _disposed) return;
        try
        {
            _showHook = SetWinEventHook(EventObjectShow, EventObjectShow, IntPtr.Zero, _winEventProc, 0, 0,
                WinEventOutOfContext | WinEventSkipOwnProcess);
            if (_showHook == IntPtr.Zero)
                FileLog.Write("taskbar", "Hook WinEvent EVENT_OBJECT_SHOW ECHOUÉ");
            else
                FileLog.Write("taskbar", "Hook WinEvent EVENT_OBJECT_SHOW installé");
        }
        catch (Exception ex)
        {
            FileLog.Write("taskbar", $"Hook WinEvent installé en échec : {ex.Message}");
        }
    }

    private void RemoveShowHook()
    {
        if (_showHook == IntPtr.Zero) return;
        UnhookWinEvent(_showHook);
        _showHook = IntPtr.Zero;
    }

    /// <summary>Callback WinEvent : quand Explorer réaffiche une fenêtre masquée, re-cacher immédiatement.</summary>
    private void WinEventCallback(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
    {
        try
        {
            if (hwnd == IntPtr.Zero || idObject != 0) return;
            if (_disposed || !_active || _mode == NativeTaskbarVisibility.Visible) return;
            foreach (var state in _trays.Values)
            {
                if (state.Handle == hwnd && state.Hidden)
                {
                    ShowWindow(hwnd, SwHide);
                    break;
                }
            }
        }
        catch { /* ne jamais lever depuis un callback système */ }
    }

    private void Evaluate()
    {
        if (_disposed || !_active) return;

        // Laisse la capture des icônes tray (miniatures DWM de la source native)
        // se terminer avant de cloquer la source : sinon captures noires/glyphes.
        if (_mode != NativeTaskbarVisibility.Visible && DateTime.UtcNow < _hideReadyAtUtc)
        {
            int remaining = (int)Math.Ceiling((_hideReadyAtUtc - DateTime.UtcNow).TotalSeconds);
            LogDiag($"delai capture tray, masquage dans {remaining} s");
            return;
        }

        var trays = FindTrayWindows();
        string diag = $"trays={trays.Count} mode={_mode} cibles={_targetMonitors.Count}";
        if (trays.Count == 0) { LogDiag(diag); return; }

        foreach (var tray in trays)
        {
            var state = GetState(tray);
            if (state is null) continue;

            bool targeted = _targetMonitors.Count == 0 || _targetMonitors.Contains(state.Monitor);
            diag = $"tray={tray} moniteur={state.Monitor} cible={targeted} mode={_mode} cache={state.Hidden}";
            if (!targeted)
            {
                if (state.Hidden) Show(state);
                LogDiag(diag);
                continue;
            }

            bool shouldHide = _mode switch
            {
                NativeTaskbarVisibility.Hidden => true,
                NativeTaskbarVisibility.HiddenWhenMaximized => AnyMaximizedWindowOnMonitor(state.Monitor),
                _ => false,
            };
            diag += $" doitCacher={shouldHide}";
            LogDiag(diag);

            if (shouldHide)
            {
                // Ne relancer Hide que si la barre n'est pas encore marquée masquée.
                // Si Explorer l'a réaffichée entre deux ticks, c'est le WinEvent hook
                // (EVENT_OBJECT_SHOW) qui re-cache immédiatement — pas le timer de 400 ms.
                // Appeler Hide() à répétition quand state.Hidden est déjà true provoque
                // un clignotement hide/unhide sur les écrans secondaires.
                if (!state.Hidden)
                {
                    Hide(state);
                    WriteRestoreScript();
                }
            }
            else if (state.Hidden)
            {
                Show(state);
            }
        }

        // Purger les handles de barres supprimées (restart Explorer, moniteur débranché).
        var stale = new List<IntPtr>();
        foreach (var handle in _trays.Keys)
        {
            if (!IsWindow(handle)) stale.Add(handle);
        }
        foreach (var handle in stale) _trays.Remove(handle);
    }

    /// <summary>Force une évaluation immédiate (appelé par l'hôte après Apply).</summary>
    public void ForceEvaluate()
    {
        if (_disposed) return;
        Evaluate();
    }

    /// <summary>
    /// Réinitialise l'état de capture d'une barre native sur un moniteur donné
    /// (position de bord d'origine, HasOriginal). À appeler quand le bord de
    /// l'AppBar custom change : la prochaine évaluation recapturera la position
    /// d'origine sur le nouveau bord.
    /// </summary>
    public void ResetTrayStatesOnMonitor(PixelRect monitor)
    {
        if (_disposed) return;
        foreach (var state in new List<TrayState>(_trays.Values))
        {
            if (state.Monitor == monitor)
            {
                state.HasOriginal = false;
                state.Hidden = false;
            }
        }
    }

    /// <summary>Définit le bord de l'AppBar custom (pour déplacer les barres natives hors écran du bon côté).</summary>
    public void SetCustomTaskbarEdge(uint edge)
    {
        if (edge > AbeBottom) edge = AbeBottom;
        _customTaskbarEdge = edge;
    }

    private void LogDiag(string diag)
    {
        if (string.Equals(diag, _lastDiag, StringComparison.Ordinal)) return;
        _lastDiag = diag;
    }

    /// <summary>Réaffiche toutes les barres natives masquées (désactivation, fermeture).</summary>
    public void RestoreAll()
    {
        foreach (var state in new List<TrayState>(_trays.Values))
        {
            if (state.Hidden) Show(state);
        }
        EnableNativeAutohide(false);
    }

    /// <summary>Restaure toutes les barres natives Windows (garde-fou, commande --restore).</summary>
    public static void RestoreNativeTaskbar() => TaskbarRestoreWatcher.RestoreNativeTaskbar();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        RestoreAll();
    }

    // ---------- Masquage / restauration ----------

    private void Hide(TrayState state)
    {
        IntPtr hwnd = state.Handle;
        try
        {
            // Déjà masquée et toujours hors écran : rien à faire (sondage régulier).
            if (state.Hidden && IsMostlyOffMonitor(QueryRect(hwnd), state.Monitor)) return;
            // Déjà masquée et invisible (SW_HIDE) : rien à faire, même si
            // Explorer a re-glissé la rect à l'écran au survol du bord —
            // une fenêtre invisible ne se rend pas quelle que soit sa rect.
            if (state.Hidden && !IsWindowVisible(hwnd)) return;
            if (!state.HasOriginal) CaptureOriginal(state);
            if (!state.HasOriginal) return;

            bool logIt = !state.Hidden;

            // 1) Retire l'enregistrement AppBar natif : la zone de travail n'est plus réservée pour elle.
            // Sans ABM_REMOVE, le shell continue de gérer la fenêtre et ignore SWP_HIDEWINDOW.
            DateTime now = DateTime.UtcNow;
            var removeData = MakeAppBarData(hwnd);
            uint removed = SHAppBarMessage(AbmRemove, ref removeData);
            if (logIt)
            {
                state.LastHideLogUtc = now;
                FileLog.Write("taskbar", $"Barre native {(removed != 0 ? "retirée (ABM_REMOVE)" : "ABM_REMOVE ignoré")} pour {hwnd}");
            }

            // 2) Cacher la fenêtre en place (pas de déplacement hors écran par calcul de bord :
            // fragile sur écran secondaire quand le custom n'est pas en bas).
            // SWP_HIDEWINDOW + ShowWindow(SW_HIDE) : une fenêtre cachée n'est pas rendue
            // quelle que soit sa rect, et Explorer ne la réaffiche pas au survol du bord.
            SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0,
                SwpHideWindow | SwpNoActivate | SwpNoMove | SwpNoSize | SwpNoZOrder);
            ShowWindow(hwnd, SwHide);
            if (logIt)
                FileLog.Write("taskbar", $"Hide : SetWindowPos(SWP_HIDEWINDOW) IsWindowVisible={IsWindowVisible(hwnd)} pour {hwnd}");

            state.Hidden = true;
            AppBarStateChanged?.Invoke();
            if (logIt)
                FileLog.Write("taskbar", $"Barre native masquée en place (moniteur {state.Monitor.Left},{state.Monitor.Top})");

            // Sauvegarde l'état de la barre pour restauration après crash (garde-fou).
            TaskbarRestoreWatcher.SaveTrayState(hwnd, state.Monitor, state.OriginalRect, state.OriginalEdge, IsWindowVisible(hwnd));
        }
        catch (Exception ex)
        {
            FileLog.Write("taskbar", $"Masquage barre native échoué : {ex.Message}");
        }
    }

    private void Show(TrayState state)
    {
        IntPtr hwnd = state.Handle;
        try
        {
            var rect = state.HasOriginal ? state.OriginalRect : QueryRect(hwnd);
            if (rect.Width > 0 && rect.Height > 0)
                SetWindowPos(hwnd, IntPtr.Zero, rect.Left, rect.Top, rect.Width, rect.Height,
                    SwpShowWindow | SwpNoActivate | SwpNoMove | SwpNoSize | SwpNoZOrder);

            ShowWindow(hwnd, SwShow);

            int cloak = 0;
            DwmSetWindowAttribute(hwnd, DwmwaCloaked, ref cloak, Marshal.SizeOf<int>());

            if (state.HasOriginal)
            {
                var data = MakeAppBarData(hwnd, state.OriginalEdge, rect);
                SHAppBarMessage(AbmNew, ref data);
                var setPos = MakeAppBarData(hwnd, state.OriginalEdge, rect);
                SHAppBarMessage(AbmSetPos, ref setPos);
            }

            bool wasHidden = state.Hidden;
            state.Hidden = false;
            if (wasHidden) AppBarStateChanged?.Invoke();
            FileLog.Write("taskbar", $"Barre native restaurée ({hwnd})");
        }
        catch (Exception ex)
        {
            FileLog.Write("taskbar", $"Restauration barre native échouée : {ex.Message}");
        }
    }

    /// <summary>Active ou désactive l'auto-hide sur TOUTES les barres natives (primaire et secondaires).</summary>
    private void EnableNativeAutohide(bool enable)
    {
        try
        {
            var trays = FindAllTrays();
            foreach (var tray in trays)
            {
                bool currently = IsNativeAutohideEnabled(tray);
                if (currently == enable) continue;
                var data = MakeAppBarData(tray);
                data.LParam = enable ? (IntPtr)AbsAutohide : IntPtr.Zero;
                uint result = SHAppBarMessage(AbmSetState, ref data);
                FileLog.Write("taskbar", $"Native autohide {(enable ? "activé" : "désactivé")} sur {tray} : result={result}");
            }
        }
        catch (Exception ex)
        {
            FileLog.Write("taskbar", $"Échec autohide natif : {ex.Message}");
        }
    }

    private static List<IntPtr> FindAllTrays()
    {
        var result = new List<IntPtr>();
        EnumWindows((hwnd, _) =>
        {
            string cls = GetClassNameText(hwnd);
            if (cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd")
                result.Add(hwnd);
            return true;
        }, IntPtr.Zero);
        return result;
    }

    private static bool IsNativeAutohideEnabled(IntPtr hwnd)
    {
        try
        {
            var data = MakeAppBarData(hwnd);
            uint result = SHAppBarMessage(AbmGetState, ref data);
            return (result & AbsAutohide) != 0;
        }
        catch { return false; }
    }

    private void CaptureOriginal(TrayState state)
    {
        state.Monitor = GetMonitorRect(state.Handle);
        var rect = QueryRect(state.Handle);
        if (rect.Width <= 0 || rect.Height <= 0)
        {
            FileLog.Write("taskbar", $"Hider.CaptureOriginal : rect invalide {rect} pour {state.Handle}");
            return;
        }

        if (IsMostlyOffMonitor(rect, state.Monitor))
        {
            // Barre déjà hors écran (auto-hide natif de Windows actif : rect
            // « peek » 2 px) : on synthétise sa position à l'écran plutôt
            // d'abandonner — sinon HasOriginal reste faux, Hide() avorte en
            // boucle et la barre réapparaît au moindre survol du bord.
            uint synthEdge = TryGetTaskbarPos(state.Handle, out _, out uint posEdge)
                ? posEdge
                : InferEdgeByOverflow(rect, state.Monitor);
            state.OriginalRect = AnchorRectAtEdge(rect, synthEdge, state.Monitor);
            state.OriginalEdge = synthEdge;
            state.HasOriginal = true;
            FileLog.Write("taskbar", $"Hider.CaptureOriginal : rect {rect} hors moniteur, position d'origine synthétisée {state.OriginalRect} bord={synthEdge}");
            return;
        }

        state.OriginalRect = rect;
        state.OriginalEdge = TryGetTaskbarPos(state.Handle, out _, out uint edge) ? edge : InferEdge(rect, state.Monitor);
        state.HasOriginal = true;
    }

    private static bool IsMostlyOffMonitor(PixelRect rect, PixelRect monitor)
    {
        int left = Math.Max(rect.Left, monitor.Left);
        int top = Math.Max(rect.Top, monitor.Top);
        int right = Math.Min(rect.Right, monitor.Right);
        int bottom = Math.Min(rect.Bottom, monitor.Bottom);
        long inside = (right > left && bottom > top) ? (long)(right - left) * (bottom - top) : 0;
        long total = Math.Max(1L, (long)rect.Width * rect.Height);
        return inside * 2 < total; // moins de la moitié visible : considérée hors écran
    }

    private static uint InferEdge(PixelRect rect, PixelRect monitor)
    {
        // Une barre pleine largeur/hauteur le long d'un bord ne peut être que
        // sur un bord perpendiculaire à son axe long : les distances aux bords
        // latéraux (0 pour une barre pleine largeur) induisaient en erreur.
        bool fullWidth = rect.Width >= monitor.Width - 2;
        bool fullHeight = rect.Height >= monitor.Height - 2;
        if (fullWidth && !fullHeight)
            return (monitor.Bottom - rect.Bottom) <= (rect.Top - monitor.Top) ? AbeBottom : AbeTop;
        if (fullHeight && !fullWidth)
            return (monitor.Right - rect.Right) <= (rect.Left - monitor.Left) ? AbeRight : AbeLeft;

        long dTop = Math.Abs((long)rect.Top - monitor.Top);
        long dBottom = Math.Abs((long)monitor.Bottom - rect.Bottom);
        long dLeft = Math.Abs((long)rect.Left - monitor.Left);
        long dRight = Math.Abs((long)monitor.Right - rect.Right);
        long min = Math.Min(Math.Min(dTop, dBottom), Math.Min(dLeft, dRight));
        if (min == dTop) return AbeTop;
        if (min == dBottom) return AbeBottom;
        if (min == dLeft) return AbeLeft;
        return AbeRight;
    }

    /// <summary>Bord par lequel le rect déborde le plus du moniteur (rect « peek » d'auto-hide natif).</summary>
    private static uint InferEdgeByOverflow(PixelRect rect, PixelRect monitor)
    {
        long overBottom = (long)rect.Bottom - monitor.Bottom;
        long overTop = (long)monitor.Top - rect.Top;
        long overRight = (long)rect.Right - monitor.Right;
        long overLeft = (long)monitor.Left - rect.Left;
        long max = Math.Max(Math.Max(overBottom, overTop), Math.Max(overRight, overLeft));
        if (max == overBottom) return AbeBottom;
        if (max == overTop) return AbeTop;
        if (max == overLeft) return AbeLeft;
        return AbeRight;
    }

    /// <summary>Rect de même taille que <paramref name="rect"/>, ancré à plat sur le bord du moniteur.</summary>
    private static PixelRect AnchorRectAtEdge(PixelRect rect, uint edge, PixelRect monitor) => edge switch
    {
        AbeTop => new PixelRect(rect.Left, monitor.Top, rect.Right, monitor.Top + rect.Height),
        AbeLeft => new PixelRect(monitor.Left, rect.Top, monitor.Left + rect.Width, rect.Bottom),
        AbeRight => new PixelRect(monitor.Right - rect.Width, rect.Top, monitor.Right, rect.Bottom),
        _ => new PixelRect(rect.Left, monitor.Bottom - rect.Height, rect.Right, monitor.Bottom), // AbeBottom
    };

    // ---------- Détection fenêtre maximisée (mode HiddenWhenMaximized) ----------

    private static bool AnyMaximizedWindowOnMonitor(PixelRect monitor)
    {
        bool found = false;
        EnumWindows((hwnd, _) =>
        {
            if (found) return false;
            try
            {
                if (!IsWindowVisible(hwnd) || IsIconic(hwnd) || !IsZoomed(hwnd)) return true;
                if (IsCloaked(hwnd)) return true; // autre bureau virtuel
                string className = GetClassNameText(hwnd);
                if (className is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "Progman" or "WorkerW") return true;
                if (!GetWindowRect(hwnd, out Rect rect)) return true;
                var windowRect = new PixelRect(rect.Left, rect.Top, rect.Right, rect.Bottom);
                int overlapW = Math.Min(windowRect.Right, monitor.Right) - Math.Max(windowRect.Left, monitor.Left);
                int overlapH = Math.Min(windowRect.Bottom, monitor.Bottom) - Math.Max(windowRect.Top, monitor.Top);
                // Fenêtre maximisée couvrant au moins la moitié du moniteur en largeur et hauteur.
                if (overlapW > monitor.Width / 2 && overlapH > monitor.Height / 2) found = true;
            }
            catch { /* fenêtre disparue pendant l'énumération */ }
            return !found;
        }, IntPtr.Zero);
        return found;
    }

    private static bool IsCloaked(IntPtr hwnd)
    {
        return DwmGetWindowAttribute(hwnd, DwmwaCloaked, out int cloaked, Marshal.SizeOf<int>()) == 0 && cloaked != 0;
    }

    // ---------- Recherche des barres natives ----------

    private TrayState? GetState(IntPtr hwnd)
    {
        if (_trays.TryGetValue(hwnd, out var existing))
        {
            existing.Monitor = GetMonitorRect(hwnd);
            return existing;
        }
        var state = new TrayState { Handle = hwnd, Monitor = GetMonitorRect(hwnd) };
        _trays[hwnd] = state;
        return state;
    }

    private static List<IntPtr> FindTrayWindows()
    {
        var result = new List<IntPtr>();
        EnumWindows((hwnd, _) =>
        {
            string className = GetClassNameText(hwnd);
            if (className is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd")
                result.Add(hwnd);
            return true;
        }, IntPtr.Zero);
        return result;
    }

    private static PixelRect GetMonitorRect(IntPtr hwnd)
    {
        IntPtr monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        if (monitor == IntPtr.Zero) return new PixelRect(0, 0, 1920, 1080);
        var info = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
        return GetMonitorInfo(monitor, ref info)
            ? new PixelRect(info.Monitor.Left, info.Monitor.Top, info.Monitor.Right, info.Monitor.Bottom)
            : new PixelRect(0, 0, 1920, 1080);
    }

    private static PixelRect QueryRect(IntPtr hwnd)
    {
        return GetWindowRect(hwnd, out Rect rect)
            ? new PixelRect(rect.Left, rect.Top, rect.Right, rect.Bottom)
            : default;
    }

    private static string GetClassNameText(IntPtr hwnd)
    {
        var builder = new StringBuilder(256);
        int length = GetClassName(hwnd, builder, builder.Capacity);
        return length > 0 ? builder.ToString() : "";
    }

    private static bool TryGetTaskbarPos(IntPtr hwnd, out PixelRect rect, out uint edge)
    {
        var data = MakeAppBarData(hwnd);
        uint result = SHAppBarMessage(AbmGetTaskbarPos, ref data);
        rect = new PixelRect(data.Rc.Left, data.Rc.Top, data.Rc.Right, data.Rc.Bottom);
        edge = data.UEdge;
        return result != 0 && rect.Width > 0 && rect.Height > 0;
    }

    private static AppBarData MakeAppBarData(IntPtr hwnd) => new()
    {
        CbSize = (uint)Marshal.SizeOf<AppBarData>(),
        HWnd = hwnd,
        UCallbackMessage = 0,
        UEdge = 0,
        Rc = new Rect(),
        LParam = IntPtr.Zero,
    };

    private static AppBarData MakeAppBarData(IntPtr hwnd, uint edge, PixelRect rect) => new()
    {
        CbSize = (uint)Marshal.SizeOf<AppBarData>(),
        HWnd = hwnd,
        UCallbackMessage = 0,
        UEdge = edge,
        Rc = new Rect { Left = rect.Left, Top = rect.Top, Right = rect.Right, Bottom = rect.Bottom },
        LParam = IntPtr.Zero,
    };

    /// <summary>
    /// Écrit un script de secours permettant de restaurer la barre native si
    /// DeskSphere est fermé brutalement pendant qu'elle est masquée.
    /// </summary>
    private static void WriteRestoreScript()
    {
        try
        {
            string dir = Path.Combine(DeskPaths.Root, "Taskbar");
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, "restore-native-taskbar.ps1");
            // Réécrire si le contenu embarqué a évolué (ex. SW_SHOW ajouté) :
            // l'ancien garde-fou « existe déjà » figeait un script obsolète.
            string? existing = File.Exists(path) ? File.ReadAllText(path) : null;
            if (string.Equals(existing, RestoreScript, StringComparison.Ordinal)) return;
            File.WriteAllText(path, RestoreScript, new System.Text.UTF8Encoding(false));
            FileLog.Write("taskbar", $"Script de restauration barre native écrit : {path}");
        }
        catch { /* secours seulement : ne jamais bloquer le masquage */ }
    }

    private const string RestoreScript = """
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Text;
public static class NativeTaskbarRestore {
    const uint DWMWA_CLOAKED = 14;
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] public struct APPBARDATA {
        public uint CbSize; public IntPtr HWnd; public uint UCallbackMessage, UEdge; public RECT Rc; public IntPtr LParam; }
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, uint a, ref int v, int n);
    [DllImport("shell32.dll")] static extern uint SHAppBarMessage(uint m, ref APPBARDATA d);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr a, int x, int y, int w, int t, uint f);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int c);
    public static void Restore() {
        EnumWindows((h, l) => {
            var sb = new StringBuilder(256); GetClassName(h, sb, 256);
            string cls = sb.ToString();
            if (cls != "Shell_TrayWnd" && cls != "Shell_SecondaryTrayWnd") return true;
            var data = new APPBARDATA { CbSize = (uint)Marshal.SizeOf(typeof(APPBARDATA)), HWnd = h };
            uint ok = SHAppBarMessage(5, ref data);
            if (ok != 0) SetWindowPos(h, IntPtr.Zero, data.Rc.Left, data.Rc.Top, data.Rc.Right-data.Rc.Left, data.Rc.Bottom-data.Rc.Top, 0x14);
            ShowWindow(h, 5);
            int cloak = 0; DwmSetWindowAttribute(h, DWMWA_CLOAKED, ref cloak, 4);
            var d2 = new APPBARDATA { CbSize = (uint)Marshal.SizeOf(typeof(APPBARDATA)), HWnd = h, UEdge = data.UEdge, Rc = data.Rc };
            SHAppBarMessage(0, ref d2); SHAppBarMessage(3, ref d2);
            return true;
        }, IntPtr.Zero);
    }
}
'@
[NativeTaskbarRestore]::Restore()
Write-Host "Barre des taches native restauree."
""";

    [StructLayout(LayoutKind.Sequential)]
    private struct AppBarData
    {
        public uint CbSize;
        public IntPtr HWnd;
        public uint UCallbackMessage;
        public uint UEdge;
        public Rect Rc;
        public IntPtr LParam;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public uint Size;
        public Rect Monitor;
        public Rect Work;
        public uint Flags;
    }

    private const uint MonitorDefaultToNearest = 2;

    private delegate bool EnumProc(IntPtr hwnd, IntPtr lParam);

    /// <summary>WinEvent declarations for EVENT_OBJECT_SHOW hook.</summary>
    private const uint EventObjectShow = 0x8002;
    private const uint WinEventOutOfContext = 0x0000;
    private const uint WinEventSkipOwnProcess = 0x0002;

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr hmodWinEventProc, WinEventDelegate lpfnWinEventProc, uint idProcess, uint idThread, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(IntPtr hWinEventHook);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumProc callback, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, StringBuilder className, int maxCount);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsZoomed(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hwnd, int command);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, uint attribute, ref int value, int size);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, uint attribute, out int value, int size);

    [DllImport("shell32.dll")]
    private static extern uint SHAppBarMessage(uint message, ref AppBarData data);
}
