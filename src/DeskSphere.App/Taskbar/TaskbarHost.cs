using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;
using DeskSphere.Core;
using DeskSphere.Core.Taskbar;
using DeskSphere.Windows;

namespace DeskSphere.App.Taskbar;

/// <summary>
/// Hôte de la barre des tâches custom : une fenêtre par moniteur (écran principal
/// seul, ou tous les écrans selon les réglages — phase 4), positionnement en pixels
/// physiques convertis en DIP via le DPI effectif de chaque moniteur, et réservation
/// de la zone de travail par enregistrement AppBar (SHAppBarMessage ABM_NEW/SETPOS)
/// sur CHAQUE moniteur : le système rogne alors la zone de travail de l'épaisseur de
/// la barre sur tous les écrans et les fenêtres maximisées ne passent plus dessous.
/// (L'ancien SPI_SETWORKAREA ne couvrait que l'écran principal et Explorer le
/// réécrivait : les fenêtres restaient derrière la barre.) En masquage automatique,
/// chaque barre coulisse indépendamment hors de son bord (bande de 2 px) et son
/// AppBar suit la même rect de cible. Le masquage de la barre native Windows 11
/// (réglage NativeTaskbar) est délégué à <see cref="NativeTaskbarHiderService"/>.
/// </summary>
public sealed class TaskbarHost : IDisposable
{
    private const double AnimationStep = 0.09;

    // Messages AppBar (SHAppBarMessage).
    private const uint AbmNew = 0x00000000;
    private const uint AbmRemove = 0x00000001;
    private const uint AbmQueryPos = 0x00000002;
    private const uint AbmSetPos = 0x00000003;
    private const uint AbeLeft = 1;
    private const uint AbeTop = 0;
    private const uint AbeRight = 2;
    private const uint AbeBottom = 3;
    private const uint AppBarCallbackMessage = 0x8001; // WM_APP+1 : notifications ignorées, réservation active

    private sealed class BarEntry
    {
        public required CustomTaskbarWindow Window { get; init; }
        public PixelRect Monitor { get; set; }
        public bool IsPrimary { get; set; }
        public double Scale { get; set; } = 1.0;
        public TaskbarPosition Position { get; set; } = TaskbarPosition.Bottom;
        public TaskbarPosition LastPosition { get; set; } = TaskbarPosition.Bottom;
        public PixelRect ShownRectPx { get; set; }
        public PixelRect HiddenRectPx { get; set; }
        public bool TargetShown { get; set; } = true;
        public double Fraction { get; set; } = 1.0;
        public bool AppBarRegistered { get; set; }
    }

    private sealed record MonitorDesc(PixelRect Rect, double Scale, bool IsPrimary);

    private readonly Action _showMainWindow;
    private readonly Action? _settingsChanged;
    private readonly VirtualDesktopService? _virtualDesktops;
    private readonly DispatcherTimer _pollTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly DispatcherTimer _animationTimer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly DispatcherTimer _desktopTimer = new() { Interval = TimeSpan.FromMilliseconds(750) };
    private readonly List<BarEntry> _entries = new();
    private readonly NativeTaskbarHiderService _nativeHider = new();
    /// <summary>Vérifie périodiquement que les fenêtres maximisées sur les écrans
    /// secondaires (et principaux) restent dans la zone de travail rognée par la barre
    /// custom. AppBar (SHAppBarMessage) ne réduit pas de façon fiable la work-area
    /// des écrans secondaires : sans cette garde, une fenêtre maximisée sur l'écran 2
    /// occupe toute la surface, y compris derrière la barre custom.</summary>
    private readonly DispatcherTimer _maximizeGuardTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };

    private Guid? _lastDesktopId;
    private bool _disposed;
    private bool _autoHide;
    /// <summary>Barre native masquée par réglage : recoiffer nos barres en permanence (cf. PollAutoHide).</summary>
    private bool _nativeHideMode;

    public TaskbarHost(Action showMainWindow, Action? settingsChanged = null, VirtualDesktopService? virtualDesktops = null)
    {
        _showMainWindow = showMainWindow;
        _settingsChanged = settingsChanged;
        _virtualDesktops = virtualDesktops;
        _nativeHider.AppBarStateChanged += ReassertCustomAppBars;
        _pollTimer.Tick += (_, _) => PollAutoHide();
        _animationTimer.Tick += OnAnimationTick;
        _desktopTimer.Tick += (_, _) => FollowCurrentDesktop();
        _maximizeGuardTimer.Tick += (_, _) => GuardMaximizedWindows();
        if (_virtualDesktops is not null) _desktopTimer.Start();
    }

    /// <summary>Déplace barres (et leurs fenêtres auxiliaires) vers le bureau virtuel courant si celui-ci a changé.</summary>
    private void FollowCurrentDesktop()
    {
        if (_disposed || _virtualDesktops is null || _entries.Count == 0) return;
        try
        {
            if (!_virtualDesktops.TryGetCurrentDesktopId(out Guid current)) return;
            if (_lastDesktopId == current) return;
            _lastDesktopId = current;
            foreach (var entry in _entries)
            {
                    IntPtr hwnd = new WindowInteropHelper(entry.Window).Handle;
                    if (hwnd != IntPtr.Zero) _virtualDesktops.TryMoveWindowToDesktop(hwnd, current);
                    entry.Window.FollowDesktop(current, _virtualDesktops);
                    // MoveWindowToDesktop (COM shell) repositionne la fenêtre de
                    // barre décalée de -hauteur en pixels physiques sans mettre à
                    // jour les propriétés WPF : réappliquer le placement ensuite.
                    PlaceWindow(entry);
                    // Recharger les icônes de zone de notification et la liste
                    // des fenêtres courantes pour le nouveau bureau virtuel,
                    // car Shell_TrayWnd est isolé par desktop. On réinitialise
                    // les caches de signature afin que les reconstructions
                    // forcent la récupération depuis le nouveau bureau.
                    entry.Window.ResetTrayAndWindowsCacheForNewDesktop();
                }
        }
        catch (Exception ex)
        {
            FileLog.Write("taskbar", $"Suivi du bureau virtuel échoué : {ex.Message}");
        }
    }

    public CustomTaskbarWindow? PrimaryWindow => _entries.FirstOrDefault(e => e.IsPrimary)?.Window;

    /// <summary>Retourne le rectangle réservé par la barre custom sur le moniteur donné, ou null si aucune barre n'y est active.</summary>
    public PixelRect? GetTaskbarReservedRect(PixelRect monitor)
    {
        var entry = _entries.FirstOrDefault(e => e.Monitor == monitor && e.TargetShown && e.Window.IsVisible);
        return entry?.ShownRectPx;
    }

    /// <summary>Retourne les rectangles de tous les moniteurs détectés.</summary>
    public IReadOnlyList<PixelRect> GetMonitorRects()
    {
        return EnumMonitors().Select(m => m.Rect).ToList();
    }

    /// <summary>Retourne tous les rectangles réservés par les barres custom actives, avec leur moniteur.</summary>
    public IReadOnlyList<(PixelRect Monitor, PixelRect Reserved)> GetAllReservedRects()
    {
        return _entries
            .Where(e => e.TargetShown && e.Window.IsVisible)
            .Select(e => (e.Monitor, e.ShownRectPx))
            .ToList();
    }

    /// <summary>Retourne le rectangle du moniteur principal, ou null si aucune entrée n'est configurée.</summary>
    public PixelRect? GetPrimaryMonitorRect()
    {
        var primary = _entries.FirstOrDefault(e => e.IsPrimary);
        return primary?.Monitor;
    }

    private static string DescribeEntry(BarEntry e)
    {
        var hwnd = new WindowInteropHelper(e.Window).Handle;
        return $"moniteur=({e.Monitor.Left},{e.Monitor.Top},{e.Monitor.Right},{e.Monitor.Bottom}) pos={e.Position} last={e.LastPosition} shown={(e.TargetShown ? "oui" : "non")} reg={(e.AppBarRegistered ? "oui" : "non")} hwnd={(hwnd == IntPtr.Zero ? "0" : "ok")}";
    }

    public void Apply(TaskbarSettings settings)
    {
        if (_disposed) return;
        if (!settings.Enabled)
        {
            HideAndRestore();
            return;
        }

        try
        {
            var monitors = EnumMonitors();
            var desired = settings.ShowOnAllMonitors
                ? monitors
                : monitors.Where(m => m.IsPrimary).ToList();
            if (desired.Count == 0 && monitors.Count > 0) desired = monitors.Take(1).ToList();

            // Moniteurs débranchés ou désactivés : fermer leurs barres.
            foreach (var entry in _entries.ToList())
            {
                if (!desired.Any(d => d.Rect == entry.Monitor)) RemoveEntry(entry);
            }

            bool wasAutoHide = _autoHide;
            _autoHide = settings.AutoHide;
            _nativeHideMode = settings.NativeTaskbar != NativeTaskbarVisibility.Visible;

            FileLog.Write("taskbar", $"Apply pos={settings.Position} showAll={settings.ShowOnAllMonitors} desired={desired.Count} entries={_entries.Count} :: " + string.Join(" | ", _entries.Select(DescribeEntry)));

            var entriesToRefit = new List<BarEntry>();

            foreach (var desc in desired)
            {
                var existing = _entries.FirstOrDefault(e => e.Monitor == desc.Rect);
                bool isNewEntry = existing is null;
                var entry = existing ?? new BarEntry { Window = CreateWindow() };
                if (isNewEntry) _entries.Add(entry);

                // Ancienne géométrie : si la barre a changé de bord/taille/longueur
                // (ou est passée de masquée à visible), il faut repousser les
                // fenêtres (normales incluses) hors de la nouvelle bande
                // réservée — voir RefitRestoredWindowsToBar / RefitMaximizedWindowsToBar.
                PixelRect oldShownRect = existing?.ShownRectPx ?? default;
                TaskbarPosition oldPosition = existing?.Position ?? settings.Position;
                bool oldTargetShown = existing?.TargetShown ?? false;

                entry.Monitor = desc.Rect;
                entry.IsPrimary = desc.IsPrimary;
                entry.Scale = desc.Scale;
                entry.Position = settings.Position;
                // Hauteur sur l'écran (fenêtre + zone réservée) : HeightDip, indépendante
                // de l'épaisseur interne (taille des icônes) — voir TaskbarSettings.
                int thicknessPx = Math.Max(1, (int)Math.Round(settings.EffectiveHeightDip * desc.Scale));
                entry.ShownRectPx = TaskbarGeometry.ComputeBarRect(desc.Rect, settings.Position, thicknessPx, settings.LengthPercent);
                entry.HiddenRectPx = TaskbarGeometry.ComputeHiddenBarRect(desc.Rect, settings.Position, thicknessPx, settings.LengthPercent, 2);

                if (!_autoHide || !wasAutoHide)
                {
                    // Activation (ou bascule d'auto-hide) : la barre repart visible.
                    // Auto-hide déjà actif : l'état masqué/montré courant est conservé.
                    entry.TargetShown = true;
                    entry.Fraction = 1.0;
                }

                var preSw = System.Diagnostics.Stopwatch.StartNew();
                entry.Window.SetMonitorContext(desc.Rect, desc.Scale, desc.IsPrimary);
                entry.Window.SetAppearance(settings);
                PlaceWindow(entry);
                if (!entry.Window.IsVisible) entry.Window.Show();
                // La première construction peut se faire avant que le Canvas des
                // icônes ait une taille réelle (fenêtre créée/masquée). Les
                // placements Custom sont alors ignorés et l'icône reste dans
                // l'ordre de flux jusqu'au prochain rafraîchissement. On force
                // donc un rebuild après mise en place/layout, avec la taille
                // réelle du canvas.
                entry.Window.UpdateLayout();
                // Réappliquer le placement après création du HWND (première Show) :
                // un Top/Left posé avant est appliqué avec un décalage.
                PlaceWindow(entry);
                FileLog.Write("taskbar", $"Pre-update moniteur=({desc.Rect.Left},{desc.Rect.Top}) pos={entry.Position} en {preSw.ElapsedMilliseconds} ms");
                // Réservation zone de travail par moniteur (après Show : handle requis).
                if (!UpdateAppBar(entry, refitMaximized: true))
                {
                    FileLog.Write("taskbar", $"Retry AppBar après échec pour {DescribeEntry(entry)}");
                    try { if (!entry.Window.IsVisible) entry.Window.Show(); } catch { /* ignore */ }
                    UpdateAppBar(entry, refitMaximized: true);
                }
                FileLog.Write("taskbar", $"Barre appliquée : {DescribeEntry(entry)}");
                // Fenêtres normales : AppBar ne déplace pas toujours les fenêtres
                // restaurées (surtout sur les écrans secondaires) quand le bord
                // ou l'épaisseur change. On les repousse hors de la nouvelle
                // bande réservée si elles la chevauchent (déplacement minimal).
                // Le refit est différé : tous les moniteurs doivent avoir leur
                // AppBar ré-enregistrée avant de déplacer des fenêtres, sinon
                // l'écran secondaire peut attendre plusieurs secondes.
                if (entry.TargetShown && !isNewEntry &&
                    (!oldTargetShown || oldPosition != entry.Position || oldShownRect != entry.ShownRectPx))
                {
                    entriesToRefit.Add(entry);
                }
            }

            foreach (var entry in entriesToRefit)
            {
                RefitMaximizedWindowsToBar(entry);
                RefitRestoredWindowsToBar(entry);
            }

            // Rafraîchissements d'icônes après toutes les réservations AppBar :
            // ils peuvent être lents (énumération des fenêtres) et ne doivent
            // pas retarder l'application du bord sur les autres moniteurs.
            foreach (var entry in _entries.ToList())
            {
                var refreshSw = System.Diagnostics.Stopwatch.StartNew();
                entry.Window.RefreshTrayIcons();
                entry.Window.RefreshRunningWindowsForce();
                FileLog.Write("taskbar", $"Refresh icônes moniteur=({entry.Monitor.Left},{entry.Monitor.Top}) en {refreshSw.ElapsedMilliseconds} ms");
            }

            // Filet de sécurité : toute entrée restée sur un autre bord (ou non
            // enregistrée) est réessayée, pour qu'un changement de position ne
            // puisse pas être appliqué à un moniteur seulement.
            foreach (var entry in _entries.ToList())
            {
                if (entry.Position == settings.Position &&
                    entry.LastPosition == entry.Position &&
                    entry.AppBarRegistered) continue;
                FileLog.Write("taskbar", $"Resync entrée non conforme : {DescribeEntry(entry)} (demandé {settings.Position})");
                if (!UpdateAppBar(entry, refitMaximized: true))
                {
                    try { if (!entry.Window.IsVisible) entry.Window.Show(); } catch { /* ignore */ }
                    if (!UpdateAppBar(entry, refitMaximized: true))
                    {
                        FileLog.Write("taskbar", $"Resync impossible pour {DescribeEntry(entry)}");
                        continue;
                    }
                }
                // La resync peut aussi servir à un moniteur dont l'AppBar a
                // été réenregistrée : les fenêtres restaurées doivent être
                // repoussées hors de la nouvelle bande.
                RefitRestoredWindowsToBar(entry);
            }
            FileLog.Write("taskbar", $"Apply terminé pos={settings.Position} :: " + string.Join(" | ", _entries.Select(DescribeEntry)));

            // Barre native Windows 11 : masquage éventuel sur tous les moniteurs
            // (pas seulement ceux portant une barre custom), afin que l'option
            // "cacher barre système" s'applique aussi aux écrans secondaires.
            var hideMonitors = settings.NativeTaskbar != NativeTaskbarVisibility.Visible
                ? monitors.Select(m => m.Rect).ToList()
                : desired.Select(m => m.Rect).ToList();
            FileLog.Write("taskbar", $"NativeHider targets: mode={settings.NativeTaskbar} count={hideMonitors.Count} rects={string.Join(";", hideMonitors.Select(m => $"({m.Left},{m.Top},{m.Right},{m.Bottom})"))}");
            _nativeHider.Apply(settings.NativeTaskbar, hideMonitors, active: true);
            _nativeHider.ForceEvaluate();

            // Garantie active : aucune fenêtre maximisée (y compris sur écran secondaire)
            // ne doit empiéter sur la zone réservée à la barre custom.
            GuardMaximizedWindows();

            bool anyShown = _entries.Any(e => e.TargetShown && e.Window.IsVisible);
            if (anyShown) _maximizeGuardTimer.Start();
            else _maximizeGuardTimer.Stop();

            if (_autoHide || _nativeHideMode) _pollTimer.Start();
            else _pollTimer.Stop();
        }
        catch (Exception ex)
        {
            FileLog.Write("taskbar", $"Affichage de la barre custom échoué : {ex.Message}");
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _pollTimer.Stop();
        _animationTimer.Stop();
        _desktopTimer.Stop();
        _maximizeGuardTimer.Stop();
        foreach (var entry in _entries.ToList()) RemoveEntry(entry);
        _nativeHider.Dispose();
    }

    private CustomTaskbarWindow CreateWindow() => new()
    {
        StartRequested = _showMainWindow,
        PinnedAppsChanged = () =>
        {
            try { _settingsChanged?.Invoke(); }
            catch (Exception ex) { FileLog.Write("taskbar", $"Callback de persistance barre échoué : {ex.Message}"); }
        },
    };

    /// <summary>
    /// Le retrait ou la restauration de l'AppBar Windows peut recalculer la zone
    /// de travail du moniteur après notre ABM_SETPOS. Réaffirme alors chaque
    /// réservation DeskSphere, puis replace les fenêtres déjà maximisées.
    /// </summary>
    private void ReassertCustomAppBars()
    {
        if (_disposed) return;
        foreach (var entry in _entries.ToList())
        {
            if (!entry.TargetShown || !entry.Window.IsVisible) continue;
            UpdateAppBar(entry, refitMaximized: true);
        }
    }

    private void RemoveEntry(BarEntry entry)
    {
        UnregisterAppBar(entry);
        _entries.Remove(entry);
        try { entry.Window.Close(); } catch { /* fenêtre déjà fermée */ }
    }

    private void HideAndRestore()
    {
        _nativeHideMode = false;
        _pollTimer.Stop();
        _animationTimer.Stop();
        _maximizeGuardTimer.Stop();
        _nativeHider.Apply(NativeTaskbarVisibility.Visible, Array.Empty<PixelRect>(), active: false);
        foreach (var entry in _entries)
        {
            entry.TargetShown = true;
            entry.Fraction = 1.0;
            UnregisterAppBar(entry);
            try { entry.Window.Hide(); } catch { /* déjà masquée */ }
        }
    }

    private void PlaceWindow(BarEntry entry)
    {
        var window = entry.Window;
        double leftPx = entry.HiddenRectPx.Left + ((entry.ShownRectPx.Left - entry.HiddenRectPx.Left) * entry.Fraction);
        double topPx = entry.HiddenRectPx.Top + ((entry.ShownRectPx.Top - entry.HiddenRectPx.Top) * entry.Fraction);
        window.Left = leftPx / entry.Scale;
        window.Top = topPx / entry.Scale;
        window.Width = entry.ShownRectPx.Width / entry.Scale;
        window.Height = entry.ShownRectPx.Height / entry.Scale;
    }

    /// <summary>
    /// Force le rect HWND interpolé (même calcul que <see cref="PlaceWindow"/>) via
    /// SetWindowPos Win32 : contourne un éventuel décalage système (ABM_SETPOS en
    /// pleine largeur décale la fenêtre de -hauteur) que la réapplication des seules
    /// propriétés WPF Left/Top ne corrige pas toujours (valeurs déjà égales à la cible).
    /// Journalise uniquement si la fenêtre avait effectivement été déplacée.
    /// </summary>
    private static void ForceWindowRect(BarEntry entry, IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        double leftPx = entry.HiddenRectPx.Left + ((entry.ShownRectPx.Left - entry.HiddenRectPx.Left) * entry.Fraction);
        double topPx = entry.HiddenRectPx.Top + ((entry.ShownRectPx.Top - entry.HiddenRectPx.Top) * entry.Fraction);
        int x = (int)Math.Round(leftPx);
        int y = (int)Math.Round(topPx);
        int w = entry.ShownRectPx.Width;
        int h = entry.ShownRectPx.Height;
        try
        {
            if (GetWindowRect(hwnd, out Rect actual)
                && (actual.Left != x || actual.Top != y || actual.Right - actual.Left != w || actual.Bottom - actual.Top != h))
            {
                FileLog.Write("taskbar", $"Fenêtre de barre déplacée par le système : rect=({actual.Left},{actual.Top},{actual.Right},{actual.Bottom}) attendue=({x},{y},{x + w},{y + h}) — replacement forcé");
            }
        }
        catch { /* diagnostic seulement */ }
        SetWindowPos(hwnd, HWND_TOPMOST, x, y, w, h, SwpNoActivate);
    }

    private void PollAutoHide()
    {
        if (_disposed) return;
        // Barre native masquée par réglage : son auto-hide Windows la fait
        // glisser SUR la nôtre au survol du bord (elle se relève topmost).
        // Recoiffer nos barres en permanence : la native reste derrière,
        // invisible, et les clics continuent d'arriver sur nos boutons.
        if (_nativeHideMode) RaiseBarsTopmost();
        if (!_autoHide) return;
        if (!GetCursorPos(out Point cursor)) return;
        PollAutoHide(cursor.X, cursor.Y);
    }

    private void RaiseBarsTopmost()
    {
        foreach (var entry in _entries)
        {
            try
            {
                IntPtr hwnd = new WindowInteropHelper(entry.Window).Handle;
                if (hwnd != IntPtr.Zero)
                    SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);
            }
            catch { /* fenêtre en cours de fermeture */ }
        }
    }

    private void PollAutoHide(int cursorX, int cursorY)
    {
        if (_disposed || !_autoHide) return;
        foreach (var entry in _entries.ToList())
        {
            if (!entry.TargetShown)
            {
                // Bord ancré conservé dans l'entrée (fiable même barre raccourcie <100%).
                if (IsCursorAtEntryEdge(entry, cursorX, cursorY))
                    SetTargetShown(entry, shown: true);
                continue;
            }

            bool cursorInBar = cursorX >= entry.ShownRectPx.Left && cursorX < entry.ShownRectPx.Right &&
                               cursorY >= entry.ShownRectPx.Top && cursorY < entry.ShownRectPx.Bottom;
            if (!cursorInBar && !entry.Window.IsPointerHovering && !entry.Window.IsPreviewOpen)
                SetTargetShown(entry, shown: false);
        }
    }

    private static bool IsCursorAtEntryEdge(BarEntry entry, int x, int y)
    {
        if (!TaskbarGeometry.IsPointAtEdge(entry.Monitor, entry.Position, x, y, 2)) return false;
        // Barre raccourcie et centrée : seul le span de la barre (pas tout le bord) rappelle la barre.
        var bar = entry.ShownRectPx;
        return TaskbarGeometry.IsHorizontal(entry.Position)
            ? x >= bar.Left && x < bar.Right
            : y >= bar.Top && y < bar.Bottom;
    }

    private void SetTargetShown(BarEntry entry, bool shown)
    {
        if (entry.TargetShown == shown) return;
        entry.TargetShown = shown;
        // La zone de travail suit la cible (barre visible = réservée, masquée = libérée).
        UpdateAppBar(entry, refitMaximized: shown);
        _animationTimer.Start();
    }

    private void OnAnimationTick(object? sender, EventArgs e)
    {
        bool anyMoving = false;
        foreach (var entry in _entries.ToList())
        {
            double target = entry.TargetShown ? 1.0 : 0.0;
            if (Math.Abs(entry.Fraction - target) > AnimationStep)
            {
                entry.Fraction += target > entry.Fraction ? AnimationStep : -AnimationStep;
                anyMoving = true;
            }
            else
            {
                entry.Fraction = target;
            }
            PlaceWindow(entry);
        }
        if (!anyMoving) _animationTimer.Stop();
    }

    // ----- Réservation zone de travail AppBar (par moniteur) -----

    private bool UpdateAppBar(BarEntry entry, bool refitMaximized = false)
    {
        try
        {
            IntPtr hwnd = new WindowInteropHelper(entry.Window).Handle;
            if (hwnd == IntPtr.Zero)
            {
                FileLog.Write("taskbar", $"UpdateAppBar ignoré : handle nul pour {DescribeEntry(entry)}");
                return false;
            }

            var desired = entry.TargetShown ? entry.ShownRectPx : entry.HiddenRectPx;
            uint edge = ToAppBarEdge(entry.Position);
            bool newlyRegistered = false;

            // Met à jour le bord de l'AppBar custom que le hider utilisera
            // pour déplacer les barres natives hors écran.
            _nativeHider.SetCustomTaskbarEdge(edge);

            if (!entry.AppBarRegistered)
            {
                newlyRegistered = true;
                var register = MakeAppBarData(hwnd, edge, desired);
                uint registered = SHAppBarMessage(AbmNew, ref register);
                if (registered == 0)
                {
                    entry.AppBarRegistered = false;
                    FileLog.Write("taskbar", $"AbmNew a échoué ({registered}) pour {DescribeEntry(entry)}");
                    return false;
                }
                entry.AppBarRegistered = true;
                FileLog.Write("taskbar", $"AppBar enregistrée moniteur=({entry.Monitor.Left},{entry.Monitor.Top},{entry.Monitor.Right},{entry.Monitor.Bottom}) bord={entry.Position} rect=({desired.Left},{desired.Top},{desired.Right},{desired.Bottom}) résultat={registered}");
            }
            else if (entry.Position != entry.LastPosition)
            {
                // La position de la barre a changé (ex. Bas → Haut) : l'ancienne
                // réservation AppBar reste sur l'ancien bord. Il faut la retirer
                // et la ré-enregistrer sur le nouveau bord pour que la zone de
                // travail suive la barre sur ce moniteur.
                var removeData = MakeAppBarData(hwnd, ToAppBarEdge(entry.LastPosition), entry.ShownRectPx);
                SHAppBarMessage(AbmRemove, ref removeData);
                FileLog.Write("taskbar", $"AppBar retirée (changement de bord {entry.LastPosition} → {entry.Position}) moniteur=({entry.Monitor.Left},{entry.Monitor.Top})");

                var register = MakeAppBarData(hwnd, edge, desired);
                uint registered = SHAppBarMessage(AbmNew, ref register);
                if (registered == 0)
                {
                    // L'ancienne réservation a été retirée : la barre est
                    // temporairement non enregistrée, le retry la réenregistrera.
                    entry.AppBarRegistered = false;
                    FileLog.Write("taskbar", $"AbmNew (ré-enregistrement) a échoué ({registered}) pour {DescribeEntry(entry)}");
                    return false;
                }
                FileLog.Write("taskbar", $"AppBar ré-enregistrée bord={entry.Position} rect=({desired.Left},{desired.Top},{desired.Right},{desired.Bottom}) résultat={registered}");
            }

            var setPos = MakeAppBarData(hwnd, edge, desired);
            var setPosResult = SHAppBarMessage(AbmSetPos, ref setPos);
            if (setPosResult == 0)
            {
                // On ne marque pas l'entrée conforme : le retry/le resync
                // réessaiera la réservation sur ce moniteur.
                FileLog.Write("taskbar", $"AbmSetPos a échoué ({setPosResult}) pour {DescribeEntry(entry)}");
                return false;
            }

            // Z-order : repasser au-dessus de la barre native pendant la
            // transition (elle redevient topmost quand elle glisse en auto-hide).
            SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);

            // ABM_SETPOS en pleine largeur (LengthPercent=100) déplace la fenêtre
            // d'une hauteur vers le haut (observé : rect HWND décalée de -hauteur
            // après l'appel, barre flottante au-dessus du bord ancré). Réappliquer
            // notre placement après coup — au Win32 près, car les propriétés WPF
            // Left/Top peuvent déjà valoir la cible et ne plus émettre de move —
            // et une fois au passage dispatcher suivant (déplacement asynchrone).
            PlaceWindow(entry);
            ForceWindowRect(entry, hwnd);
            try
            {
                entry.Window.Dispatcher.BeginInvoke(new Action(() =>
                {
                    try
                    {
                        PlaceWindow(entry);
                        ForceWindowRect(entry, new WindowInteropHelper(entry.Window).Handle);
                    }
                    catch { /* réassertion seulement */ }
                }), DispatcherPriority.Loaded);
            }
            catch { /* dispatcher seulement */ }

            // Windows ne redimensionne pas les fenêtres déjà maximisées quand
            // la zone de travail change par AppBar : leurs bas resteraient
            // sous la barre. On les réajuste à l'enregistrement / à l'affichage.
            if (entry.TargetShown && (newlyRegistered || entry.Position != entry.LastPosition))
                RefitMaximizedWindowsToBar(entry);

            entry.LastPosition = entry.Position;
            return true;
        }
        catch (Exception ex)
        {
            FileLog.Write("taskbar", $"Enregistrement AppBar échoué : {ex.Message} ({DescribeEntry(entry)})");
            return false;
        }
    }

    /// <summary>
    /// Repousse les fenêtres normales (non maximisées) du moniteur hors de la
    /// bande réservée à la barre custom. AppBar ne déplace pas toujours les
    /// fenêtres restaurées quand le bord change (surtout écrans secondaires) :
    /// sans ce rafraîchissement, leurs bas resteraient sous la barre. Seules
    /// les fenêtres chevauchant réellement la zone rognée sont modifiées, et
    /// le déplacement est minimal (l'ancre opposée est conservée).
    /// </summary>
    private void RefitRestoredWindowsToBar(BarEntry entry)
    {
        int refitted = 0;
        try
        {
            IntPtr ownBar = new WindowInteropHelper(entry.Window).Handle;
            bool horizontal = TaskbarGeometry.IsHorizontal(entry.Position);
            int thicknessPx = Math.Max(1, horizontal ? entry.ShownRectPx.Height : entry.ShownRectPx.Width);
            PixelRect workArea = TaskbarGeometry.ShrinkWorkArea(entry.Monitor, entry.Position, thicknessPx);

            EnumWindows((hwnd, _) =>
            {
                try
                {
                    if (hwnd == ownBar) return true;
                    if (!IsWindowVisible(hwnd) || IsIconic(hwnd) || IsZoomed(hwnd)) return true;
                    GetWindowThreadProcessId(hwnd, out uint pid);
                    if (pid == (uint)Environment.ProcessId) return true;
                    IntPtr monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
                    if (monitor == IntPtr.Zero) return true;
                    var info = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
                    if (!GetMonitorInfo(monitor, ref info)) return true;
                    var rect = new PixelRect(info.Monitor.Left, info.Monitor.Top, info.Monitor.Right, info.Monitor.Bottom);
                    if (rect != entry.Monitor) return true;

                    if (!GetWindowRect(hwnd, out Rect wr)) return true;

                    Rect clamped = wr;
                    switch (entry.Position)
                    {
                        case TaskbarPosition.Bottom when wr.Bottom > workArea.Bottom:
                            if (wr.Bottom - wr.Top <= workArea.Height) clamped.Bottom = workArea.Bottom;
                            else { clamped.Top = workArea.Top; clamped.Bottom = workArea.Bottom; }
                            break;
                        case TaskbarPosition.Top when wr.Top < workArea.Top:
                            if (wr.Bottom - wr.Top <= workArea.Height) clamped.Top = workArea.Top;
                            else { clamped.Top = workArea.Top; clamped.Bottom = workArea.Bottom; }
                            break;
                        case TaskbarPosition.Left when wr.Left < workArea.Left:
                            if (wr.Right - wr.Left <= workArea.Width) clamped.Left = workArea.Left;
                            else { clamped.Left = workArea.Left; clamped.Right = workArea.Right; }
                            break;
                        case TaskbarPosition.Right when wr.Right > workArea.Right:
                            if (wr.Right - wr.Left <= workArea.Width) clamped.Right = workArea.Right;
                            else { clamped.Left = workArea.Left; clamped.Right = workArea.Right; }
                            break;
                        default:
                            return true;
                    }

                    if (clamped.Left == wr.Left && clamped.Top == wr.Top &&
                        clamped.Right == wr.Right && clamped.Bottom == wr.Bottom) return true;

                    SetWindowPos(hwnd, HWND_TOP, clamped.Left, clamped.Top,
                        clamped.Right - clamped.Left, clamped.Bottom - clamped.Top,
                        SwpNoActivate | SwpNoZOrder | SwpFrameChanged);
                    refitted++;
                }
                catch { /* fenêtre disparue pendant l'énumération */ }
                return true;
            }, IntPtr.Zero);
        }
        catch { /* réajustement seulement : ne jamais bloquer l'AppBar */ }
        if (refitted > 0)
            FileLog.Write("taskbar", $"Fenêtres normales repoussées de la barre custom (moniteur {entry.Monitor}, bord {entry.Position}) : {refitted}");
    }

    /// <summary>Vérifie toutes les fenêtres maximisées sur les moniteurs porteurs d'une barre
    /// custom visible et les repousse hors de la zone réservée (épaisseur de la barre).
    /// Appelée à l'application des réglages et par un timer de garde, car AppBar ne réduit
    /// pas de façon fiable la work-area des écrans secondaires.</summary>
    private void GuardMaximizedWindows()
    {
        if (_disposed) return;
        foreach (var entry in _entries.ToList())
        {
            if (!entry.TargetShown || !entry.Window.IsVisible) continue;
            RefitMaximizedWindowsToBar(entry);
        }
    }

    /// <summary>Repousse les fenêtres maximisées du moniteur de <paramref name="entry"/> hors
    /// de la bande réservée à la barre custom (bas/haut/gauche/droite selon la position).</summary>
    private void RefitMaximizedWindowsToBar(BarEntry entry)
    {
        int refitted = 0;
        try
        {
            IntPtr ownBar = new WindowInteropHelper(entry.Window).Handle;
            bool horizontal = TaskbarGeometry.IsHorizontal(entry.Position);
            int thicknessPx = Math.Max(1, horizontal ? entry.ShownRectPx.Height : entry.ShownRectPx.Width);
            PixelRect workArea = TaskbarGeometry.ShrinkWorkArea(entry.Monitor, entry.Position, thicknessPx);

            EnumWindows((hwnd, _) =>
            {
                try
                {
                    if (hwnd == ownBar) return true;
                    if (!IsWindowVisible(hwnd) || IsIconic(hwnd) || !IsZoomed(hwnd)) return true;
                    GetWindowThreadProcessId(hwnd, out uint pid);
                    if (pid == (uint)Environment.ProcessId) return true;
                    IntPtr monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
                    if (monitor == IntPtr.Zero) return true;
                    var info = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
                    if (!GetMonitorInfo(monitor, ref info)) return true;
                    var rect = new PixelRect(info.Monitor.Left, info.Monitor.Top, info.Monitor.Right, info.Monitor.Bottom);
                    if (rect != entry.Monitor) return true;

                    if (!GetWindowRect(hwnd, out Rect wr)) return true;

                    bool overlapsReserved = entry.Position switch
                    {
                        TaskbarPosition.Bottom => wr.Bottom > workArea.Bottom,
                        TaskbarPosition.Top => wr.Top < workArea.Top,
                        TaskbarPosition.Left => wr.Left < workArea.Left,
                        TaskbarPosition.Right => wr.Right > workArea.Right,
                        _ => false
                    };
                    if (!overlapsReserved) return true;

                    ShowWindow(hwnd, SW_RESTORE);
                    SetWindowPos(hwnd, HWND_TOP, workArea.Left, workArea.Top, workArea.Width, workArea.Height,
                        SwpNoActivate | SwpNoZOrder | SwpFrameChanged);
                    refitted++;
                }
                catch { /* fenêtre disparue pendant l'énumération */ }
                return true;
            }, IntPtr.Zero);
        }
        catch { /* réajustement seulement : ne jamais bloquer l'UI */ }
        if (refitted > 0)
            FileLog.Write("taskbar", $"Fenêtres maximisées repoussées de la barre custom (moniteur {entry.Monitor}) : {refitted}");
    }

    private static void UnregisterAppBar(BarEntry entry)
    {
        if (!entry.AppBarRegistered) return;
        entry.AppBarRegistered = false;
        try
        {
            IntPtr hwnd = new WindowInteropHelper(entry.Window).Handle;
            if (hwnd == IntPtr.Zero) return;
            var data = MakeAppBarData(hwnd, 0, entry.ShownRectPx);
            SHAppBarMessage(AbmRemove, ref data);
            FileLog.Write("taskbar", "AppBar désenregistrée (zone de travail libérée)");
        }
        catch { /* fenêtre déjà détruite : le système a déjà nettoyé */ }
    }

    private static uint ToAppBarEdge(TaskbarPosition position) => position switch
    {
        TaskbarPosition.Top => AbeTop,
        TaskbarPosition.Left => AbeLeft,
        TaskbarPosition.Right => AbeRight,
        _ => AbeBottom,
    };

    private static AppBarData MakeAppBarData(IntPtr hwnd, uint edge, PixelRect rect) => new()
    {
        CbSize = (uint)Marshal.SizeOf<AppBarData>(),
        HWnd = hwnd,
        UCallbackMessage = AppBarCallbackMessage,
        UEdge = edge,
        Rc = new Rect { Left = rect.Left, Top = rect.Top, Right = rect.Right, Bottom = rect.Bottom },
        LParam = IntPtr.Zero,
    };

    // ----- Énumération des moniteurs -----

    private static List<MonitorDesc> EnumMonitors()
    {
        var result = new List<MonitorDesc>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (monitor, _, _, _) =>
        {
            var info = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
            if (monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref info))
            {
                var rect = new PixelRect(info.Monitor.Left, info.Monitor.Top, info.Monitor.Right, info.Monitor.Bottom);
                double scale = 1.0;
                if (GetDpiForMonitor(monitor, MDT_EFFECTIVE_DPI, out uint dpiX, out _) == 0 && dpiX > 0)
                    scale = dpiX / 96.0;
                result.Add(new MonitorDesc(rect, scale, (info.Flags & MONITORINFOF_PRIMARY) != 0));
            }
            return true;
        }, IntPtr.Zero);

        if (result.Count == 0)
            result.Add(new MonitorDesc(new PixelRect(0, 0, 1920, 1080), 1.0, true));
        return result;
    }

    // ----- AppBar (SHAppBarMessage) -----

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

    [DllImport("shell32.dll")]
    private static extern uint SHAppBarMessage(uint message, ref AppBarData data);

    private const int MDT_EFFECTIVE_DPI = 0;
    private const uint MONITORINFOF_PRIMARY = 0x00000001;

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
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

    // Le 3e paramètre natif (LPRECT intersecté) n'est pas utilisé : signature en IntPtr brut.
    private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr dc, IntPtr clipRect, IntPtr param);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clipRect, MonitorEnumProc callback, IntPtr param);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr monitor, int dpiType, out uint dpiX, out uint dpiY);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out Point point);

    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private static readonly IntPtr HWND_TOP = new(0);
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpFrameChanged = 0x0020;
    private const uint MonitorDefaultToNearest = 2;
    private const int SW_RESTORE = 9;
    private const int SW_MAXIMIZE = 3;

    private delegate bool WindowEnumProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(WindowEnumProc callback, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsZoomed(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hwnd, int command);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
}
