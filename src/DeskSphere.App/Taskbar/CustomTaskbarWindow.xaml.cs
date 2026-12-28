using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Interop;
using System.Windows.Shapes;
using System.Windows.Threading;
using System.Runtime.InteropServices;
using DeskSphere.App.Localization;
using DeskSphere.Core;
using DeskSphere.Core.Taskbar;
using DeskSphere.Windows;

namespace DeskSphere.App.Taskbar;

/// <summary>
/// Fenêtre de la barre des tâches custom DeskSphere : sans bordure, transparente,
/// toujours au premier plan, jamais activée. Positionnement écran, zone de travail
/// et auto-hide sont gérés par <see cref="TaskbarHost"/> ; cette fenêtre dessine le
/// panneau (forme/couleur/opacité), TOUTES les icônes dans un panneau unique et
/// réordonnable par glisser-déposer (bouton Windows, bouton DeskSphere, Affichage
/// des tâches, applications épinglées, fenêtres ouvertes — ordre persisté dans
/// <see cref="TaskbarSettings.IconOrder"/>), la zone de notification intégrée
/// (vrais boutons avec icônes capturées et flyouts DeskSphere : volume, batterie,
/// réseau) et l'horloge avec date. Survol d'un bouton = aperçus DWM des fenêtres.
/// </summary>
public partial class CustomTaskbarWindow : Window
{
    private const double PreviewWidthDip = 420;
    private const double PreviewHeightDip = 300;
    private const double PreviewGapDip = 8;

    private static readonly Brush HighlightBrush = Freeze(new SolidColorBrush(Color.FromArgb(42, 255, 255, 255)));
    private static readonly Brush IndicatorBrush = Freeze(new SolidColorBrush(Color.FromArgb(190, 255, 255, 255)));
    private static readonly Brush PanelBorderBrush = Freeze(new SolidColorBrush(Color.FromArgb(30, 255, 255, 255)));
    private static readonly Brush SeparatorBrush = Freeze(new SolidColorBrush(Color.FromArgb(60, 255, 255, 255)));
    private static readonly Brush TransparentBrush = Freeze(new SolidColorBrush(Colors.Transparent));
    private static readonly Brush FlyoutButtonBrush = Freeze(new SolidColorBrush(Color.FromArgb(255, 46, 52, 70)));
    private static readonly Brush FlyoutAccentBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x7F, 0xDB, 0xFF)));
    private static readonly Brush FlyoutMutedBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xA7, 0xB0, 0xBE)));

    public enum TrayKind { Volume, Battery, Network, Hidden, QuickSettings, Other }

    private sealed record IconDescriptor(string Token, string Kind, Func<Button> Factory, long StableOrder = long.MaxValue);

    private readonly DispatcherTimer _clockTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _windowsTimer = new() { Interval = TimeSpan.FromMilliseconds(1500) };
    private readonly DispatcherTimer _previewTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private readonly DispatcherTimer _previewHideTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private readonly DispatcherTimer _trayTimer = new() { Interval = TimeSpan.FromSeconds(4) };
    /// <summary>Retry rapide de l'actualisation tray (utile juste après un changement de bureau virtuel, avant que le pont XAML du nouveau bureau soit prêt).</summary>
    private readonly DispatcherTimer _trayRetryTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _syntheticRestoreTimer = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private readonly DispatcherTimer _foregroundCaptureTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly DispatcherTimer _dragDelayTimer = new() { Interval = TimeSpan.FromMilliseconds(150) };

    private readonly List<ThumbnailPreviewWindow> _previews = new();
    private readonly Dictionary<string, string> _resolvedTargets = new(StringComparer.OrdinalIgnoreCase);
    // Bitmaps d'icônes tray capturés via miniatures DWM transitoires (voir RefreshTrayIcons).
    private readonly Dictionary<string, BitmapSource> _trayIconCache = new(StringComparer.OrdinalIgnoreCase);

    private TaskbarSettings _settings = TaskbarSettings.Default();
    /// <summary>Taille des boutons d'icônes (DIP), dérivée de l'épaisseur choisie, bornée par la hauteur écran (HeightDip).</summary>
    private double _iconSize = 44;
    /// <summary>Espaceurs invisibles séparant les segments des formes multi-docks (mesurés pour dessiner les panneaux).</summary>
    private readonly List<Border> _segmentSpacers = new();
    private bool _shapeDrawQueued;
    /// <summary>Conteneur des icônes : StackPanel en flux (Left/Center), Canvas en placement libre (Custom).</summary>
    private Panel? _iconsPanel;
    /// <summary>Canvas du placement libre : chaque icône y est positionnée en absolu (Left/Top), jamais en flux.</summary>
    private Canvas? _iconsCanvas;
    /// <summary>Position Canvas du bouton dragué au départ du geste (placement libre uniquement).</summary>
    private double _dragStartCanvasX;
    private double _dragStartCanvasY;
    private StackPanel? _trayPanel;
    private TextBlock? _clock;
    private TrayFlyoutWindow? _trayFlyout;
    private string _windowsSignature = "\0not-built";
    private readonly Dictionary<long, long> _runningWindowOrder = new();
    private long _nextRunningWindowOrder;
    private string _traySignature = "\0not-built";
    /// <summary>Barre native cachée par l'hôte : ne plus interroger UIA (source cloaked, timeouts ~60 s).</summary>
    private bool _nativeHidden;
    /// <summary>Boutons UIA dernièrement construits (réutilisables sans UIA quand la barre native est cachée).</summary>
    private List<TrayButtonInfo> _cachedTrayButtons = new();
    private bool _isPointerOverBar;
    private bool _isPointerOverPreview;
    private bool _restoreAfterSyntheticClick;
    private List<RunningWindow>? _pendingPreviewWindows;
    private Button? _pendingPreviewAnchor;
    private Button? _currentPreviewAnchor;
    private PixelRect _monitorPx;
    private double _monitorScale = 1.0;
    private bool _isPrimaryMonitor;
    private bool _hasMonitorContext;

    // Icônes réellement présentes dans la zone de notification, y compris celles
    // masquées temporairement par le mode « cercle unique » : l'aperçu en a
    // besoin pour retrouver les cartes dès que l'utilisateur repasse en Cartes.
    private readonly Dictionary<string, TrayPreviewIcon> _fullTrayIconByKey = new(StringComparer.Ordinal);
    /// <summary>Icônes de débordement pré-chargées par hydratation (pop-up ouvert) : jamais purgées du map complet.</summary>

    /// <summary>Boutons de débordement hydratés, réutilisés pour afficher les icônes en mode « toutes les icônes » quand le pop-up est fermé.</summary>
    // Hydration supprimée : le popup overflow n'est plus capturé.


    /// <summary>Index registre (exe + PNG) utilisé pour résoudre les icônes sans nom fiable.</summary>
    private static readonly Lazy<IReadOnlyList<NativeTrayService.RegistryIconEntry>> RegistryIconIndex =
        new(() => NativeTrayService.BuildRegistryIconIndex(), isThreadSafe: true);
    /// <summary>Cellules de la grille Custom occupées : index de cellule → jeton de l'icône. Permet d'empêcher plusieurs icônes par case.</summary>
    private readonly Dictionary<int, string> _gridOccupied = new();

    // Glisser-déposer des icônes (maintien du clic gauche + déplacement).
    // Le bouton dragué SUIT le curseur (RenderTransform, aucun impact layout) et
    // un marqueur d'insertion indique la position cible ; l'ordre n'est commité
    // qu'au relâchement. Surtout : RefreshRunningWindows est suspendu pendant le
    // drag — auparavant le timer (1,5 s / changement de fenêtre active) reconstruisait
    // les boutons en plein drag, le bouton dragué disparaissait du panneau
    // (index=-1 dans les logs) et le déplacement n'était jamais persisté.
    private Button? _dragButton;
    private Point _dragStartWindowPoint;
    private bool _dragging;
    private bool _suppressIconClick;
    private int _dragStartButtonOrdinal = -1;
    private int _dragInsertButtonIndex = -1;
    private DragMarkerAdorner? _dragMarker;

    /// <summary>Action du bouton DeskSphere (ouvre la fenêtre principale DeskSphere, distinct du bouton Windows).</summary>
    public Action? StartRequested { get; set; }

    /// <summary>Notifie l'hôte qu'un épinglage/désépinage ou un réordonnancement depuis la barre a modifié les réglages (persistance).</summary>
    public Action? PinnedAppsChanged { get; set; }

    /// <summary>Déplace les fenêtres auxiliaires (aperçus, flyout tray) vers le bureau virtuel donné ; l'hôte déplace la barre elle-même.</summary>
    public void FollowDesktop(Guid desktopId, VirtualDesktopService virtualDesktops)
    {
        foreach (var preview in _previews)
        {
            IntPtr hwnd = new WindowInteropHelper(preview).Handle;
            if (hwnd != IntPtr.Zero) virtualDesktops.TryMoveWindowToDesktop(hwnd, desktopId);
        }
        if (_trayFlyout is { IsVisible: true })
        {
            IntPtr hwnd = new WindowInteropHelper(_trayFlyout).Handle;
            if (hwnd != IntPtr.Zero) virtualDesktops.TryMoveWindowToDesktop(hwnd, desktopId);
        }
    }

    /// <summary>Curseur sur la barre ou un aperçu : l'hôte ne doit pas masquer la barre (auto-hide).</summary>
    public bool IsPointerHovering => _isPointerOverBar || _isPointerOverPreview;

    /// <summary>Un aperçu est affiché : l'hôte attend sa fermeture avant de masquer la barre.</summary>
    public bool IsPreviewOpen => _previews.Count > 0;

    public CustomTaskbarWindow()
    {
        InitializeComponent();
        _clockTimer.Tick += (_, _) => UpdateClock();
        _windowsTimer.Tick += (_, _) => RefreshRunningWindows();
        _trayTimer.Tick += (_, _) => RefreshTrayIcons();
        _trayRetryTimer.Tick += (_, _) =>
        {
            _trayRetryTimer.Stop();
            RefreshTrayIcons();
        };
        _foregroundCaptureTimer.Tick += (_, _) => CaptureForegroundWindow();
        _previewTimer.Tick += (_, _) => { _previewTimer.Stop(); ShowPendingPreview(); };
        _previewHideTimer.Tick += (_, _) => { _previewHideTimer.Stop(); HidePreviews(); };
        _syntheticRestoreTimer.Tick += (_, _) =>
        {
            _syntheticRestoreTimer.Stop();
            if (_restoreAfterSyntheticClick)
            {
                _restoreAfterSyntheticClick = false;
                try { Show(); } catch { /* fenêtre déjà fermée */ }
                RefreshTrayIcons();
            }
        };
        _dragDelayTimer.Tick += (_, _) =>
        {
            _dragDelayTimer.Stop();
            if (_dragButton is not null && !_dragging)
            {
                _dragging = true;
                CancelPendingPreview();
                HidePreviews();
                CloseTrayFlyout();
                _dragButton.Opacity = 0.45;
                Panel.SetZIndex(_dragButton, 10);
                if (_dragStartButtonOrdinal < 0) _dragStartButtonOrdinal = ButtonOrdinalOf(_dragButton);
                if (_settings.Alignment == TaskbarAlignment.Custom && _iconsCanvas is not null)
                {
                    try
                    {
                        Point origin = _dragButton.TranslatePoint(new Point(0, 0), _iconsCanvas);
                        _dragStartCanvasX = origin.X;
                        _dragStartCanvasY = origin.Y;
                    }
                    catch { _dragStartCanvasX = 0; _dragStartCanvasY = 0; }
                }
                FileLog.Write("taskbar", $"Drag démarré (timer) : {_dragButton.Tag}");
            }
        };
        PreviewMouseMove += OnIconDragMouseMove;
        PreviewMouseLeftButtonUp += OnIconDragMouseUp;
        SizeChanged += (_, _) => ScheduleShapeRedraw();
        IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is true)
            {
                RefreshTrayIcons();
                RefreshRunningWindows();
            }
            else
            {
                CloseTrayFlyout();
                HidePreviews();
            }
        };
        MouseEnter += (_, _) => { _isPointerOverBar = true; _previewHideTimer.Stop(); };
        MouseLeave += (_, _) =>
        {
            _isPointerOverBar = false;
            CancelPendingPreview();
            if (_previews.Count > 0) _previewHideTimer.Start();
        };
        _clockTimer.Start();
        _windowsTimer.Start();
        _trayTimer.Start();
        _foregroundCaptureTimer.Start();
        Closed += (_, _) =>
        {
            _clockTimer.Stop();
            _windowsTimer.Stop();
            _previewTimer.Stop();
            _previewHideTimer.Stop();
            _trayTimer.Stop();
            _trayRetryTimer.Stop();
            _foregroundCaptureTimer.Stop();
            _syntheticRestoreTimer.Stop();
            _dragDelayTimer.Stop();
            HidePreviews();
            CloseTrayFlyout();
            _trayFlyout?.Dispose();
            _trayFlyout = null;
        };
    }

    /// <summary>Capture périodiquement les fenêtres visibles pour alimenter le cache des aperçus (réutilisé si fenêtre réduite).</summary>
    private void CaptureForegroundWindow()
    {
        try
        {
            if (!IsVisible) return;
            var windows = RunningWindowTracker.Refresh();
            foreach (var win in windows)
            {
                if (win.Handle == IntPtr.Zero) continue;
                if (IsIconic(win.Handle)) continue; // fenêtre réduite : capture inexploitable, on garde le cache existant
                var image = ThumbnailPreviewWindow.CaptureWindowBitmap(win.Handle);
                if (image is not null)
                    ThumbnailPreviewWindow.UpdateVisibleCache(win.Handle, image, image.PixelWidth, image.PixelHeight);
            }
        }
        catch (Exception ex)
        {
            FileLog.Write("taskbar", $"Capture fenêtres visibles échouée : {ex.Message}");
        }
    }

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hwnd);

    [StructLayout(LayoutKind.Sequential)]
    private struct Win32Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out Win32Rect rect);

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, StringBuilder className, int maxCount);

    /// <summary>Renseigne le moniteur hôte (pixels physiques, échelle, principal) pour la zone tray intégrée et les aperçus.</summary>
    public void SetMonitorContext(PixelRect monitorPx, double scale, bool isPrimary)
    {
        bool changed = !_hasMonitorContext || monitorPx != _monitorPx || isPrimary != _isPrimaryMonitor || Math.Abs(scale - _monitorScale) > 0.001;
        _monitorPx = monitorPx;
        _monitorScale = scale;
        _isPrimaryMonitor = isPrimary;
        _hasMonitorContext = true;
        if (changed)
        {
            _traySignature = "\0not-built";
            _cachedTrayButtons = new List<TrayButtonInfo>();
            RefreshTrayIcons();
        }

    }

    private bool _pendingAppearanceRebuild;
    private bool _layoutUpdatedHooked;

    private void OnLayoutUpdated(object? sender, EventArgs e)
    {
        if (!_pendingAppearanceRebuild) return;
        var canvas = _iconsCanvas;
        if (canvas is null || canvas.ActualWidth <= 0 || canvas.ActualHeight <= 0) return;
        _pendingAppearanceRebuild = false;
        RefreshRunningWindows(force: true);
    }

    /// <summary>Applique forme, couleur, opacité et orientation, puis reconstruit le contenu.</summary>
    public void SetAppearance(TaskbarSettings settings)
    {
        _settings = settings;
        _settings.PinnedApps ??= new List<PinnedTaskbarApp>();
        _settings.IconOrder ??= new List<string>();
        bool wasNativeHidden = _nativeHidden;
        _nativeHidden = settings.NativeTaskbar != NativeTaskbarVisibility.Visible;
        if (wasNativeHidden && !_nativeHidden) _traySignature = "\0not-built"; // native réaffichée : ré-enquêter le tray
        HidePreviews();
        CloseTrayFlyout();
        // La hauteur choisie (épaisseur) pilote aussi la taille des icônes, en
        // dock/pilule comme en barre pleine : 56 DIP → 44 (comportement historique).
        // Épaisseur = taille des icônes ; hauteur écran (HeightDip) bornée séparément :
        // les icônes ne dépassent jamais la hauteur occupée sur l'écran.
        _iconSize = Math.Clamp(Math.Min(settings.ThicknessDip, settings.EffectiveHeightDip) - 12, 24, 110);
        double radius = TaskbarGeometry.GetCornerRadiusDip(settings.Shape, settings.EffectiveHeightDip);
        PanelBorder.CornerRadius = new CornerRadius(radius);
        bool canvasShape = TaskbarGeometry.UsesCanvasBackground(settings.Shape);
        BackgroundCanvas.Visibility = canvasShape ? Visibility.Visible : Visibility.Collapsed;
        if (canvasShape)
        {
            // Fond dessiné par canvas (parallélépipède / multi-docks) : le Border
            // devient transparent et pleine fenêtre, le canvas dessine ses
            // propres retraits (panneaux flottants).
            PanelBorder.Margin = new Thickness(0);
            PanelBorder.Background = TransparentBrush;
            PanelBorder.BorderBrush = TransparentBrush;
        }
        else
        {
            PanelBorder.Margin = settings.Shape switch
            {
                TaskbarShape.Dock => new Thickness(10),
                TaskbarShape.Pill => new Thickness(6),
                _ => new Thickness(0),
            };
            PanelBorder.Background = MakeBackground(settings);
            PanelBorder.BorderBrush = PanelBorderBrush;
        }
        RebuildLayout();
        RefreshRunningWindows(force: true);
        if (!_layoutUpdatedHooked)
        {
            LayoutUpdated += OnLayoutUpdated;
            _layoutUpdatedHooked = true;
        }
        if (_iconsCanvas is { ActualWidth: > 0, ActualHeight: > 0 })
            _pendingAppearanceRebuild = false;
        else
            _pendingAppearanceRebuild = true;
        RefreshTrayIcons();

        ScheduleShapeRedraw();
    }

    public void RefreshRunningWindows() => RefreshRunningWindows(force: false);

    /// <summary>Reconstruit immédiatement les icônes, y compris les placements Custom.</summary>
    public void RefreshRunningWindowsForce() => RefreshRunningWindows(force: true);

    private void RefreshRunningWindows(bool force)
    {
        if (_iconsPanel is null) return;
        // Jamais de reconstruction pendant un drag en cours (voir _dragButton).
        if (_dragButton is not null) return;
        var windows = RunningWindowTracker.Refresh();
        foreach (var window in windows)
        {
            long handle = window.Handle.ToInt64();
            if (!_runningWindowOrder.ContainsKey(handle))
                _runningWindowOrder[handle] = _nextRunningWindowOrder++;
        }
        IntPtr foreground = RunningWindowTracker.GetForegroundWindowHandle();
        // Le bouton DeskSphere est une commande de fenêtre, pas un raccourci permanent :
        // quand la fenêtre est envoyée au tray, son icône ne doit plus rester dans la barre.
        bool mainWindowVisible = Application.Current?.MainWindow?.IsVisible ?? true;
        string pinnedSignature = string.Join("|", _settings.PinnedApps.Select(p => p.Path + ">" + p.EffectiveTargetPath));
        string signature = pinnedSignature + "\0" +
            string.Join("|", windows.Select(w => $"{w.Handle.ToInt64()}:{w.Title}:{w.IconPath}")) +
            $"@{foreground.ToInt64()}" +
            $"|mainVisible={mainWindowVisible}" +
            $"|{string.Join(",", _settings.IconOrder ?? new List<string>())}" +
            $"|{_settings.ShowWindowsButton}/{_settings.ShowTaskViewButton}" +
            $"|{_settings.Alignment}/{_settings.Shape}/{_iconSize:0.#}/{_settings.EffectiveHeightDip:0.#}/{Width:0}/{Height:0}" +
            $"|{string.Join(",", (_settings.IconPlacements ?? new List<IconPlacement>()).Select(p => $"{p.Token}@{p.X:0.#},{p.Y:0.#}"))}";
        if (!force && signature == _windowsSignature) return;
        _windowsSignature = signature;

        var matchedHandles = new HashSet<long>();
        var descriptors = new List<IconDescriptor>();
        if (_settings.ShowWindowsButton)
            descriptors.Add(new IconDescriptor("sys:windows", "sys", MakeWindowsButton));
        // Pas de bouton "DeskSphere" séparé : la fenêtre principale (MainWindow)
        // est incluse comme fenêtre running (voir RunningWindowTracker), ce qui donne
        // l'icône de l'appli quand elle est visible/réduite et permet le toggle
        // (restaurer/minimiser).
        if (_settings.ShowTaskViewButton)
            descriptors.Add(new IconDescriptor("sys:taskview", "sys", MakeTaskViewButton));

        foreach (var pin in _settings.PinnedApps)
        {
            var matches = windows.Where(w => MatchesPinned(pin, w)).ToList();
            foreach (var match in matches) matchedHandles.Add(match.Handle.ToInt64());
            string token = PinToken(pin);
            descriptors.Add(new IconDescriptor(token, "pin", () => MakePinnedButton(pin, matches, foreground)));
        }

        foreach (var window in windows)
        {
            if (matchedHandles.Contains(window.Handle.ToInt64())) continue;
            long stableOrder = _runningWindowOrder[window.Handle.ToInt64()];
            descriptors.Add(new IconDescriptor(RunToken(window), "run", () => MakeRunningButton(window, foreground), stableOrder));
        }

        var ordered = OrderDescriptors(descriptors);
        bool hasPin = ordered.Any(d => d.Kind == "pin");
        bool separatorPlaced = false;
        bool horizontal = TaskbarGeometry.IsHorizontal(_settings.Position);

        // Multi-docks : indices de boutons où insérer les espaceurs séparant les
        // panneaux (segments contigus de taille ~égale, horloge en fin de barre).
        int segments = TaskbarGeometry.GetSegmentCount(_settings.Shape);
        var segmentSplits = new HashSet<int>();
        if (segments > 1)
        {
            for (int s = 1; s < segments; s++)
            {
                int split = (int)Math.Ceiling(ordered.Count * (double)s / segments);
                if (split > 0 && split < ordered.Count) segmentSplits.Add(split);
            }
        }

        // Défense : un adorner survivrait au Clear() des enfants (couche séparée).
        if (_dragMarker is not null)
        {
            try { AdornerLayer.GetAdornerLayer(_dragMarker.AdornedElement)?.Remove(_dragMarker); } catch { /* déjà retiré */ }
            _dragMarker = null;
        }

        _segmentSpacers.Clear();
        _iconsPanel.Children.Clear();

        // Placement libre : conteneur Canvas, positions ABSOLUES (aucun flux) —
        // une icône peut rester seule à gauche, une autre tout à droite, etc.
        if (_settings.Alignment == TaskbarAlignment.Custom && _iconsCanvas is not null)
        {
            BuildFreePlacement(ordered, horizontal);
            ScheduleShapeRedraw();
            return;
        }

        // Flux (Left/Center) : boutons créés une fois ; longueurs le long de l'axe
        // connues sans layout (_iconSize + marges 2+2, séparateur = 13 DIP).
        var buttons = new List<Button>();
        var lengths = new List<double>();
        foreach (var descriptor in ordered)
        {
            var button = descriptor.Factory();
            button.Tag = descriptor.Token;
            AttachDrag(button, descriptor.Token);
            double len = (horizontal ? button.Width : button.Height) + 4;
            if (descriptor.Kind == "run" && hasPin && !separatorPlaced && buttons.Count > 0)
            {
                len += 13; // séparateur avant la première fenêtre (dans son segment)
                separatorPlaced = true;
            }
            buttons.Add(button);
            lengths.Add(len);
        }

        // Multi-docks : découpes choisies pour que TOUS les segments aient la
        // même longueur — plus long segment (dernier + tray/horloge) visé, les
        // autres complétés par un remplisseur invisible en fin de segment.
        var splits = new List<int>();
        var fillers = new Dictionary<int, double>();
        if (segments > 1 && buttons.Count >= segments)
        {
            double windowAlong = horizontal ? Width : Height;
            ComputeEqualSegmentFillers(lengths, segments, TrayClockLength(horizontal), windowAlong, splits, fillers);
        }
        else if (segments > 1)
        {
            splits.AddRange(segmentSplits);
        }

        separatorPlaced = false;
        int segmentIndex = 0;
        for (int i = 0; i < buttons.Count; i++)
        {
            if (splits.Contains(i) && _iconsPanel.Children.Count > 0)
            {
                _iconsPanel.Children.Add(MakeSegmentSpacer());
                segmentIndex++;
            }
            if (ordered[i].Kind == "run" && hasPin && !separatorPlaced && _iconsPanel.Children.Count > 0)
            {
                _iconsPanel.Children.Add(MakeSeparator());
                separatorPlaced = true;
            }
            _iconsPanel.Children.Add(buttons[i]);

            bool segmentEnds = i == buttons.Count - 1 || splits.Contains(i + 1);
            if (segmentEnds && fillers.TryGetValue(segmentIndex, out double filler) && filler > 0.5)
                _iconsPanel.Children.Add(MakeFiller(filler, horizontal));
        }
        // Le fond canvas (segments multi-docks) se mesure APRÈS le passage de layout.
        ScheduleShapeRedraw();
    }

    /// <summary>
    /// Longueur cumulée tray + horloge (dernier segment multi-docks), calculée
    /// sans layout : boutons tray (largeur/hauteur + marges) et texte d'horloge
    /// mesuré (FormattedText, même police/taille que l'affichage).
    /// </summary>
    private double TrayClockLength(bool horizontal)
    {
        double tray = 0;
        if (_trayPanel is not null && _trayPanel.Visibility == Visibility.Visible)
        {
            foreach (var child in _trayPanel.Children.OfType<FrameworkElement>())
            {
                double d = horizontal ? child.Width : child.Height;
                if (double.IsNaN(d) || d <= 0)
                {
                    try { child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity)); d = horizontal ? child.DesiredSize.Width : child.DesiredSize.Height; }
                    catch { d = 0; }
                }
                tray += d + (horizontal ? child.Margin.Left + child.Margin.Right : child.Margin.Top + child.Margin.Bottom);
            }
        }

        double clock = 0;
        if (_clock is not null && !string.IsNullOrWhiteSpace(_clock.Text))
        {
            try
            {
                var formatted = new FormattedText(
                    _clock.Text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                    new Typeface(_clock.FontFamily, _clock.FontStyle, _clock.FontWeight, _clock.FontStretch),
                    _clock.FontSize, Brushes.Black, 1);
                clock = horizontal
                    ? formatted.Width + _clock.Margin.Left + _clock.Margin.Right
                    : formatted.Height + _clock.Margin.Top + _clock.Margin.Bottom;
            }
            catch { clock = 0; }
        }

        double len = tray + clock;
        // Tray pas encore rafraîchi (rebuild avant RefreshTrayIcons) : estimer large.
        return len > 10 ? len + 6 : (horizontal ? 150 : 90);
    }

    /// <summary>
    /// Répartition multi-docks à longueurs ÉGALES, quelle que soit la répartition
    /// des icônes : quand la longueur de la fenêtre est connue, chaque segment
    /// vise exactement (fenêtre − retraits − écarts) / nombre de segments
    /// (dernier segment : cible − tray/horloge, le reliquat étant absorbé par
    /// l'espace libre avant tray/horloge) ; remplisseurs invisibles en fin de
    /// segment pour égaler les longueurs. Repli (fenêtre pas encore placée) :
    /// découpes minimisant le plus long segment, tray/horloge inclus dans le dernier.
    /// </summary>
    private static void ComputeEqualSegmentFillers(List<double> lengths, int segments, double trayClock, double windowAlong, List<int> splits, Dictionary<int, double> fillers)
    {
        int n = lengths.Count;
        var prefix = new double[n + 1];
        for (int i = 0; i < n; i++) prefix[i + 1] = prefix[i] + lengths[i];
        double SegLen(int from, int toExclusive) => prefix[toExclusive] - prefix[from];

        List<int[]> Candidates()
        {
            var all = new List<int[]>();
            if (segments == 2)
            {
                for (int i = 1; i < n; i++) all.Add(new[] { i });
            }
            else
            {
                for (int i = 1; i < n - 1; i++)
                    for (int j = i + 1; j < n; j++)
                        all.Add(new[] { i, j });
            }
            return all;
        }

        double GapsTotal() => (segments - 1) * SegmentGapDip;

        if (windowAlong > (segments * 60) && !double.IsNaN(windowAlong))
        {
            double target = (windowAlong - 8 - GapsTotal()) / segments;
            var targets = new double[segments];
            for (int s = 0; s < segments; s++)
                targets[s] = s == segments - 1 ? Math.Max(40, target - trayClock) : target;

            int[]? best = null;
            double bestCost = double.MaxValue;
            foreach (var candidate in Candidates())
            {
                double cost = 0;
                int prev = 0;
                for (int s = 0; s < segments; s++)
                {
                    int to = s < candidate.Length ? candidate[s] : n;
                    double diff = SegLen(prev, to) - targets[s];
                    cost += diff * diff;
                    prev = to;
                }
                if (cost < bestCost) { bestCost = cost; best = candidate; }
            }
            if (best is null) return;
            splits.AddRange(best);
            int from = 0;
            for (int s = 0; s < segments - 1; s++)
            {
                double filler = targets[s] - SegLen(from, best[s]);
                if (filler > 0.5) fillers[s] = filler;
                from = best[s];
            }
            return;
        }

        // Repli : minimiser le plus long segment (tray/horloge dans le dernier).
        double SegLenWithTray(int from, int toExclusive, bool last) => SegLen(from, toExclusive) + (last ? trayClock : 0);
        int[]? bestFallback = null;
        double bestMax = double.MaxValue;
        double bestCostFallback = double.MaxValue;
        foreach (var candidate in Candidates())
        {
            var lens = new List<double>();
            int prev = 0;
            foreach (int s in candidate) { lens.Add(SegLenWithTray(prev, s, false)); prev = s; }
            lens.Add(SegLenWithTray(prev, n, true));
            double max = lens.Max();
            double cost = lens.Sum(l => (max - l) * (max - l));
            if (max < bestMax - 0.01 || (Math.Abs(max - bestMax) <= 0.01 && cost < bestCostFallback))
            {
                bestFallback = candidate;
                bestMax = max;
                bestCostFallback = cost;
            }
        }
        if (bestFallback is null) return;
        splits.AddRange(bestFallback);
        int fromFallback = 0;
        for (int s = 0; s < segments; s++)
        {
            int to = s < bestFallback.Length ? bestFallback[s] : n;
            double len = SegLenWithTray(fromFallback, to, s == segments - 1);
            double filler = bestMax - len;
            if (filler > 0.5) fillers[s] = filler;
            fromFallback = to;
        }
    }

    /// <summary>Remplisseur invisible en fin de segment multi-dock (longueurs égales).</summary>
    private Border MakeFiller(double lengthDip, bool horizontal) => new()
    {
        Background = TransparentBrush,
        Width = horizontal ? lengthDip : double.NaN,
        Height = horizontal ? double.NaN : lengthDip,
        VerticalAlignment = VerticalAlignment.Stretch,
        HorizontalAlignment = HorizontalAlignment.Stretch,
    };

    /// <summary>
    /// Placement libre (Custom) : chaque icône reçoit sa position ABSOLUE dans le
    /// Canvas (X le long de la barre depuis son début, Y forcé au centrage vertical).
    /// Sans placement enregistré, l'icône suit le curseur de flux (ordre actuel).
    /// GARDE-FOU : placements invalides (hors cadre, chevauchement) sont ignorés.
    /// </summary>
    private void BuildFreePlacement(List<IconDescriptor> ordered, bool horizontal)
    {
        var canvas = _iconsCanvas!;
        double canvasCross = horizontal ? canvas.ActualHeight : canvas.ActualWidth;
        double centeredCross = canvasCross > 0
            ? Math.Max(0, (canvasCross - _iconSize) / 2)
            : Math.Max(0, (_settings.EffectiveHeightDip - _iconSize) / 2);
        double cellSize = Math.Max(1, _iconSize + _settings.IconSpacingDip);
        double canvasAlong = horizontal ? canvas.ActualWidth : canvas.ActualHeight;
        int maxCells = canvasAlong > 0 ? Math.Max(1, (int)(canvasAlong / cellSize)) : ordered.Count;
        _gridOccupied.Clear();
        int cellIndex = 0;
        foreach (var descriptor in ordered)
        {
            var button = descriptor.Factory();
            button.Tag = descriptor.Token;
            button.Margin = new Thickness(0);
            AttachDrag(button, descriptor.Token);
            // Placement sur grille : chaque icône occupe une case, pas de chevauchement.
            var placement = FindPlacement(descriptor.Token);
            double gridX = placement?.X ?? (cellIndex * cellSize);
            // GARDE-FOU : valider le placement enregistré (snap + anti-chevauchement).
            // Si le placement est invalide (hors cadre, case occupée), on le traite comme non enregistré.
            bool placementValid = placement is not null;
            if (placementValid)
            {
                int snappedIdx = (int)Math.Round(gridX / cellSize);
                snappedIdx = Math.Clamp(snappedIdx, 0, maxCells - 1);
                gridX = snappedIdx * cellSize;
                // Si la case est déjà prise par une autre icône, invalider ce placement.
                if (_gridOccupied.ContainsKey(snappedIdx))
                    placementValid = false;
            }
            if (!placementValid)
            {
                // Placement auto : trouver la prochaine case libre.
                int idx = cellIndex % maxCells;
                int attempts = 0;
                while (_gridOccupied.ContainsKey(idx) && attempts < maxCells + ordered.Count)
                {
                    cellIndex++;
                    idx = cellIndex % maxCells;
                    attempts++;
                }
                gridX = idx * cellSize;
                _gridOccupied[idx] = descriptor.Token;
            }
            else
            {
                _gridOccupied[(int)Math.Round(gridX / cellSize)] = descriptor.Token;
            }
            double along = Math.Max(0, gridX);
            // FORCER le centrage vertical : ignorer Y enregistré, toujours centré.
            double cross = centeredCross;
            if (horizontal)
            {
                Canvas.SetLeft(button, along);
                Canvas.SetTop(button, cross);
            }
            else
            {
                Canvas.SetTop(button, along);
                Canvas.SetLeft(button, cross);
            }
            canvas.Children.Add(button);
            cellIndex++;
        }
    }

    private IconPlacement? FindPlacement(string token) =>
        (_settings.IconPlacements ?? new List<IconPlacement>()).FirstOrDefault(p =>
            string.Equals(p.Token, token, StringComparison.OrdinalIgnoreCase));

    /// <summary>Espace invisible entre deux panneaux multi-docks ; sa position mesurée borne les rectangles du fond canvas.</summary>
    private Border MakeSegmentSpacer()
    {
        bool horizontal = TaskbarGeometry.IsHorizontal(_settings.Position);
        var spacer = new Border
        {
            Background = TransparentBrush,
            Width = horizontal ? SegmentGapDip : double.NaN,
            Height = horizontal ? double.NaN : SegmentGapDip,
            VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        _segmentSpacers.Add(spacer);
        return spacer;
    }

    private const double SegmentGapDip = 14;

    private List<IconDescriptor> OrderDescriptors(List<IconDescriptor> descriptors)
    {
        var orderIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var order = _settings.IconOrder ?? new List<string>();
        for (int i = 0; i < order.Count; i++)
        {
            if (!string.IsNullOrWhiteSpace(order[i]) && !orderIndex.ContainsKey(order[i]))
                orderIndex[order[i]] = i;
        }
        return descriptors
            .Select((descriptor, index) => (descriptor, index))
            .OrderBy(t => orderIndex.TryGetValue(t.descriptor.Token, out int idx) ? idx : int.MaxValue)
            // EnumWindows renvoie l'ordre de z-order, qui change à chaque
            // activation/minimisation. Les fenêtres non épinglées gardent leur
            // rang d'apparition, après les boutons système et les épinglés.
            .ThenBy(t => t.descriptor.Kind == "run" ? 1 : 0)
            .ThenBy(t => t.descriptor.Kind == "run" ? t.descriptor.StableOrder : t.index)
            .ThenBy(t => t.index)
            .Select(t => t.descriptor)
            .ToList();
    }

    private Border MakeSeparator()
    {
        bool horizontal = TaskbarGeometry.IsHorizontal(_settings.Position);
        return new Border
        {
            Background = SeparatorBrush,
            Margin = new Thickness(6),
            Width = horizontal ? 1 : double.NaN,
            Height = horizontal ? double.NaN : 1,
            VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
    }

    internal static string PinToken(PinnedTaskbarApp pin) =>
        "pin:" + RunningWindowTracker.NormalizePath(pin.Path);

    internal static string RunToken(RunningWindow window) =>
        "run:" + RunningWindowTracker.NormalizePath(string.IsNullOrWhiteSpace(window.IconPath) ? window.Title : window.IconPath) +
        "|" + window.Title;

    internal static double GetIconSize(TaskbarSettings settings) =>
        Math.Clamp(Math.Min(settings.ThicknessDip, settings.EffectiveHeightDip) - 12, 24, 110);

    private Button MakePinnedButton(PinnedTaskbarApp pin, List<RunningWindow> matches, IntPtr foreground)
    {
        bool anyForeground = matches.Any(m => m.Handle == foreground);
        var button = new Button
        {
            Width = _iconSize,
            Height = _iconSize,
            Margin = new Thickness(2),
            Background = anyForeground ? HighlightBrush : TransparentBrush,
            BorderThickness = new Thickness(0),
            Focusable = false,
            ToolTip = matches.Count switch
            {
                0 => pin.DisplayName,
                1 => matches[0].Title,
                _ => $"{pin.DisplayName} ({matches.Count})",
            },
            ContextMenu = MakePinnedMenu(pin, matches),
        };
        button.Content = MakeIconBlock(pin.EffectiveTargetPath, pin.Path, pin.DisplayName, matches.Count);
        button.Click += (_, _) => OnPinnedButtonClick(pin, matches);
        AttachHover(button, matches);
        return button;
    }

    private Button MakeRunningButton(RunningWindow window, IntPtr foreground)
    {
        var button = new Button
        {
            ToolTip = window.Title,
            Width = _iconSize,
            Height = _iconSize,
            Margin = new Thickness(2),
            Background = window.Handle == foreground ? HighlightBrush : TransparentBrush,
            BorderThickness = new Thickness(0),
            Focusable = false,
            ContextMenu = MakeRunningMenu(window),
        };
        button.Content = MakeIconBlock(window.IconPath, null, window.Title, 1);
        button.Click += (_, _) =>
        {
            if (ConsumeIconClickSuppression()) return;
            RunningWindowTracker.ActivateOrMinimize(window.Handle);
        };
        AttachHover(button, new List<RunningWindow> { window });
        return button;
    }

    private void OnPinnedButtonClick(PinnedTaskbarApp pin, List<RunningWindow> matches)
    {
        if (ConsumeIconClickSuppression()) return;
        HidePreviews();
        if (matches.Count == 0)
        {
            LaunchPinned(pin);
        }
        else if (matches.Count == 1)
        {
            RunningWindowTracker.ActivateOrMinimize(matches[0].Handle);
        }
        else
        {
            var foreground = RunningWindowTracker.GetForegroundWindowHandle();
            var target = matches.FirstOrDefault(m => m.Handle == foreground) ?? matches[0];
            RunningWindowTracker.Activate(target.Handle);
        }
    }

    private ContextMenu MakePinnedMenu(PinnedTaskbarApp pin, List<RunningWindow> matches)
    {
        var menu = new ContextMenu();
        var openItem = new MenuItem { Header = Loc.Get("Taskbar_OpenApp") };
        openItem.Click += (_, _) =>
        {
            if (matches.Count > 0) RunningWindowTracker.ActivateOrMinimize(matches[0].Handle);
            else LaunchPinned(pin);
        };
        var unpinItem = new MenuItem { Header = Loc.Get("Taskbar_UnpinApp") };
        unpinItem.Click += (_, _) => UnpinApp(pin);
        menu.Items.Add(openItem);
        menu.Items.Add(unpinItem);
        return menu;
    }

    private ContextMenu MakeRunningMenu(RunningWindow window)
    {
        var menu = new ContextMenu();
        if (!string.IsNullOrWhiteSpace(window.IconPath))
        {
            var pinItem = new MenuItem { Header = Loc.Get("Taskbar_PinApp") };
            pinItem.Click += (_, _) => PinWindow(window);
            menu.Items.Add(pinItem);
        }
        var minimizeItem = new MenuItem { Header = Loc.Get("Taskbar_MinimizeWindow") };
        minimizeItem.Click += (_, _) => RunningWindowTracker.Minimize(window.Handle);
        var closeItem = new MenuItem { Header = Loc.Get("Taskbar_CloseWindow") };
        closeItem.Click += (_, _) => RunningWindowTracker.CloseWindow(window.Handle);
        menu.Items.Add(minimizeItem);
        menu.Items.Add(closeItem);
        return menu;
    }

    private object MakeIconBlock(string? primaryPath, string? fallbackPath, string displayName, int runningCount)
        => BuildIconBlock(primaryPath, fallbackPath, displayName, runningCount, _iconSize);

    /// <summary>
    /// Bloc icône + indicateur de fenêtres ouvertes, même rendu que la barre custom.
    /// </summary>
    internal static UIElement BuildIconBlock(string? primaryPath, string? fallbackPath, string displayName, int runningCount, double iconSize)
    {
        var source = ResolveTaskbarIconSource(primaryPath, fallbackPath);
        double iconDip = Math.Max(14, iconSize * 0.55);
        UIElement iconElement = source is not null
            ? new Image { Source = source, Width = iconDip, Height = iconDip, Stretch = Stretch.Uniform }
            : new TextBlock
            {
                Text = displayName.Length > 0 ? displayName[..1].ToUpperInvariant() : "?",
                FontSize = Math.Max(12, iconSize * 0.4),
                Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };

        var panel = new StackPanel
        {
            Orientation = Orientation.Vertical,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        panel.Children.Add(iconElement);
        panel.Children.Add(new Border
        {
            Height = 3,
            CornerRadius = new CornerRadius(1.5),
            Background = IndicatorBrush,
            Width = runningCount switch { 0 => 8, 1 => 18, _ => 26 },
            Margin = new Thickness(0, 2, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
            Opacity = runningCount == 0 ? 0.35 : 1.0,
        });
        return panel;
    }

    /// <summary>
        /// Icône d'une fenêtre ou d'un épinglage pour la barre. L'application DeskSphere
        /// utilise toujours Resources/icon.png (même visuel que la fenêtre et le tray),
        /// jamais l'icône extraite de l'exe.
        /// </summary>
        private static ImageSource? ResolveTaskbarIconSource(string? primaryPath, string? fallbackPath)
        {
            string? ownExe = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(ownExe) &&
                !string.IsNullOrWhiteSpace(primaryPath) &&
                string.Equals(RunningWindowTracker.NormalizePath(primaryPath),
                    RunningWindowTracker.NormalizePath(ownExe), StringComparison.OrdinalIgnoreCase))
            {
                var resource = LoadAppIconResource();
                if (resource is not null) return resource;
            }
            return RunningWindowTracker.GetIcon(primaryPath) ?? RunningWindowTracker.GetIcon(fallbackPath);
        }

        private static ImageSource? LoadAppIconResource()
        {
            try
            {
                var bmp = new BitmapImage(new Uri("pack://application:,,,/Resources/icon.png"));
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                if (!AppIconResourceLogged)
                {
                    AppIconResourceLogged = true;
                    FileLog.Write("taskbar", "Icône taskbar DeskSphere : Resources/icon.png (chargée)");
                }
                return bmp;
            }
            catch (Exception ex)
            {
                FileLog.Write("taskbar", $"Chargement de Resources/icon.png pour la taskbar échoué : {ex.Message}");
                return null;
            }
        }

        private static bool AppIconResourceLogged;

        // ---------- Glisser-déposer des icônes (Windows, DeskSphere, TaskView, épinglés, fenêtres) ----------

    private void AttachDrag(Button button, string token)
    {
        button.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Left) return;
            _suppressIconClick = false;
            _dragButton = button;
            _dragging = false;
            _dragInsertButtonIndex = -1;
            _dragStartButtonOrdinal = -1;
            if (_iconsPanel is not null)
            {
                int ordinal = -1;
                foreach (var child in _iconsPanel.Children)
                {
                    if (child is not Button) continue;
                    ordinal++;
                    if (ReferenceEquals(child, button)) { _dragStartButtonOrdinal = ordinal; break; }
                }
            }
            try { _dragStartWindowPoint = e.GetPosition(this); }
            catch { _dragStartWindowPoint = new Point(0, 0); }
            try { button.CaptureMouse(); } catch { /* capture déjà prise par ButtonBase */ }
            // Démarrer le timer de 1s pour autoriser le drag
            _dragDelayTimer.Stop();
            _dragDelayTimer.Start();
        };
    }

    private void OnIconDragMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragButton is null || _iconsPanel is null) return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            _dragDelayTimer.Stop();
            CancelDragVisuals(restoreFreePosition: true);
            _dragButton = null;
            _dragging = false;
            return;
        }

        Point windowPoint = e.GetPosition(this);
        if (!_dragging)
        {
            // Démarrer le drag dès que la souris bouge au-delà d'un petit seuil
            // (comportement standard Windows), sans attendre le timer.
            double dx = windowPoint.X - _dragStartWindowPoint.X;
            double dy = windowPoint.Y - _dragStartWindowPoint.Y;
            if (Math.Sqrt((dx * dx) + (dy * dy)) >= 4)
            {
                _dragDelayTimer.Stop();
                _dragging = true;
                CancelPendingPreview();
                HidePreviews();
                CloseTrayFlyout();
                _dragButton.Opacity = 0.45;
                Panel.SetZIndex(_dragButton, 10);
                if (_dragStartButtonOrdinal < 0) _dragStartButtonOrdinal = ButtonOrdinalOf(_dragButton);
                if (_settings.Alignment == TaskbarAlignment.Custom && _iconsCanvas is not null)
                {
                    try
                    {
                        Point origin = _dragButton.TranslatePoint(new Point(0, 0), _iconsCanvas);
                        _dragStartCanvasX = origin.X;
                        _dragStartCanvasY = origin.Y;
                    }
                    catch { _dragStartCanvasX = 0; _dragStartCanvasY = 0; }
                }
                FileLog.Write("taskbar", $"Drag démarré (souris) : {_dragButton.Tag}");
            }
            return;
        }

        var panel = _iconsPanel;
        bool horizontal = TaskbarGeometry.IsHorizontal(_settings.Position);

        // Le bouton dragué suit le curseur le long de l'axe (transform local, layout inchangé).
        double axisDelta = horizontal
            ? windowPoint.X - _dragStartWindowPoint.X
            : windowPoint.Y - _dragStartWindowPoint.Y;
        if (_settings.Alignment == TaskbarAlignment.Custom && _iconsCanvas is not null)
        {
            // Placement sur grille : le bouton suit le curseur mais snap à la
            // case la plus proche. Empêche plusieurs icônes par case.
            double dx = windowPoint.X - _dragStartWindowPoint.X;
            double dy = windowPoint.Y - _dragStartWindowPoint.Y;
            double canvasAlong = horizontal ? _iconsCanvas.ActualWidth : _iconsCanvas.ActualHeight;
            double canvasCross = horizontal ? _iconsCanvas.ActualHeight : _iconsCanvas.ActualWidth;
            double cellSize = Math.Max(1, _iconSize + _settings.IconSpacingDip);
            int maxCells = canvasAlong > 0 ? Math.Max(1, (int)(canvasAlong / cellSize)) : 1;
            double rawAlong = (horizontal ? _dragStartCanvasX : _dragStartCanvasY) + (horizontal ? dx : dy);
            double rawCross = (horizontal ? _dragStartCanvasY : _dragStartCanvasX) + (horizontal ? dy : dx);

            // Libérer la case précédente de l'icône draguée (si elle y était enregistrée).
            string? draggedToken = _dragButton.Tag as string;
            if (draggedToken is not null)
            {
                int oldCell = (int)Math.Round((horizontal ? Canvas.GetLeft(_dragButton) : Canvas.GetTop(_dragButton)) / cellSize);
                oldCell = Math.Clamp(oldCell, 0, maxCells - 1);
                if (_gridOccupied.TryGetValue(oldCell, out var oldTok)
                    && string.Equals(oldTok, draggedToken, StringComparison.OrdinalIgnoreCase))
                    _gridOccupied.Remove(oldCell);
            }

            int targetCell = (int)Math.Round(rawAlong / cellSize);
            targetCell = Math.Clamp(targetCell, 0, maxCells - 1);
            bool cellOccupiedByOther = _gridOccupied.TryGetValue(targetCell, out var occToken)
                && !string.Equals(occToken, draggedToken, StringComparison.OrdinalIgnoreCase);
            int finalCell = cellOccupiedByOther
                ? (int)Math.Round((horizontal ? Canvas.GetLeft(_dragButton) : Canvas.GetTop(_dragButton)) / cellSize)
                : targetCell;
            finalCell = Math.Clamp(finalCell, 0, maxCells - 1);
            // Ré-enregistrer la case occupée par l'icône draguée.
            if (draggedToken is not null) _gridOccupied[finalCell] = draggedToken;

            double along = finalCell * cellSize;
            // FORCER le centrage vertical pendant le drag : l'icône reste centrée,
            // seul l'axe horizontal suit le curseur (snap grille).
            double centeredCross = canvasCross > 0
                ? Math.Max(0, (canvasCross - _iconSize) / 2)
                : Math.Max(0, (_settings.EffectiveHeightDip - _iconSize) / 2);
            double cross = centeredCross;
            if (horizontal)
            {
                Canvas.SetLeft(_dragButton, along);
                Canvas.SetTop(_dragButton, cross);
            }
            else
            {
                Canvas.SetTop(_dragButton, along);
                Canvas.SetLeft(_dragButton, cross);
            }
            return;
        }
        _dragButton.RenderTransform = new TranslateTransform(horizontal ? axisDelta : 0, horizontal ? 0 : axisDelta);

        // Index d'insertion = premier bouton (hors dragué) dont le centre est après le curseur.
        Point panelPoint = e.GetPosition(panel);
        double axisPos = horizontal ? panelPoint.X : panelPoint.Y;
        int buttonCount = 0;
        int insertButtonIndex = int.MaxValue;
        int ordinal = -1;
        foreach (var child in panel.Children)
        {
            if (child is not Button) continue;
            ordinal++;
            buttonCount++;
            if (ReferenceEquals(child, _dragButton)) continue;
            if (child is not FrameworkElement sibling || sibling.ActualWidth <= 0) continue;
            Point origin = sibling.TranslatePoint(new Point(0, 0), panel);
            double center = horizontal
                ? origin.X + (sibling.ActualWidth / 2)
                : origin.Y + (sibling.ActualHeight / 2);
            if (axisPos < center) { insertButtonIndex = ordinal; break; }
        }
        if (insertButtonIndex == int.MaxValue) insertButtonIndex = buttonCount;
        _dragInsertButtonIndex = insertButtonIndex;

        UpdateDragMarker(panel, horizontal, insertButtonIndex);
    }

    private int ButtonOrdinalOf(Button button)
    {
        if (_iconsPanel is null) return -1;
        int ordinal = -1;
        foreach (var child in _iconsPanel.Children)
        {
            if (child is not Button sibling) continue;
            ordinal++;
            if (ReferenceEquals(sibling, button)) return ordinal;
        }
        return -1;
    }

    private void UpdateDragMarker(Panel panel, bool horizontal, int insertButtonIndex)
    {
        try
        {
            var layer = AdornerLayer.GetAdornerLayer(panel);
            if (layer is null) return;
            if (_dragMarker is null || _dragMarker.AdornedElement != panel)
            {
                _dragMarker = new DragMarkerAdorner(panel, horizontal);
                layer.Add(_dragMarker);
            }

            // X/Y du marqueur : centre de l'espace entre le bouton précédent et le bouton cible.
            double axisPos;
            var buttons = panel.Children.OfType<Button>().ToList();
            int target = Math.Clamp(insertButtonIndex, 0, buttons.Count);
            if (target >= buttons.Count)
            {
                var last = buttons[^1];
                Point origin = last.TranslatePoint(new Point(0, 0), panel);
                axisPos = horizontal ? origin.X + last.ActualWidth + 3 : origin.Y + last.ActualHeight + 3;
            }
            else
            {
                var next = buttons[target];
                Point origin = next.TranslatePoint(new Point(0, 0), panel);
                axisPos = (horizontal ? origin.X : origin.Y) - 3;
            }
            _dragMarker.AxisPosition = axisPos;
            _dragMarker.InvalidateVisual();
        }
        catch { /* marqueur seulement visuel : ne jamais bloquer le drag */ }
    }

    private void CancelDragVisuals(bool restoreFreePosition = false)
    {
        if (_dragMarker is not null)
        {
            try { AdornerLayer.GetAdornerLayer(_dragMarker.AdornedElement)?.Remove(_dragMarker); } catch { /* déjà retiré */ }
            _dragMarker = null;
        }
        if (_dragButton is not null)
        {
            _dragButton.RenderTransform = null;
            _dragButton.Opacity = 1.0;
            Panel.SetZIndex(_dragButton, 0);
            if (restoreFreePosition && _settings.Alignment == TaskbarAlignment.Custom && _iconsCanvas is not null)
            {
                // Geste annulé en placement libre : l'icône revient à sa place de départ.
                try
                {
                    Canvas.SetLeft(_dragButton, _dragStartCanvasX);
                    Canvas.SetTop(_dragButton, _dragStartCanvasY);
                }
                catch { /* position seulement */ }
            }
        }
    }

    /// <summary>Trait vertical/horizontal d'insertion dessiné sur le panneau pendant le drag.</summary>
    private sealed class DragMarkerAdorner : Adorner
    {
        private readonly bool _horizontal;
        public double AxisPosition { get; set; }

        public DragMarkerAdorner(UIElement adorned, bool horizontal)
            : base(adorned)
        {
            _horizontal = horizontal;
            IsHitTestVisible = false;
        }

        protected override void OnRender(DrawingContext drawingContext)
        {
            base.OnRender(drawingContext);
            var element = AdornedElement as FrameworkElement;
            double length = element is null ? 0 : (_horizontal ? element.ActualHeight : element.ActualWidth);
            if (length <= 0) return;
            var brush = new SolidColorBrush(Color.FromRgb(0x7F, 0xDB, 0xFF));
            brush.Freeze();
            var rect = _horizontal
                ? new Rect(AxisPosition - 1.5, 2, 3, length - 4)
                : new Rect(2, AxisPosition - 1.5, length - 4, 3);
            drawingContext.DrawRoundedRectangle(brush, null, rect, 1.5, 1.5);
        }
    }

    private void OnIconDragMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_dragButton is null) return;
        var button = _dragButton;
        bool wasDragging = _dragging;
        int insertButtonIndex = _dragInsertButtonIndex;
        int startOrdinal = _dragStartButtonOrdinal;
        CancelDragVisuals();
        _dragButton = null;
        _dragging = false;
        _dragInsertButtonIndex = -1;
        // Clic simple (pas de drag) : ne surtout pas relâcher la capture ici.
        // Cet handler Preview (tunnel) tourne AVANT ButtonBase.MouseLeftButtonUp :
        // ReleaseMouseCapture prématuré => ButtonBase ne lève jamais Click =>
        // aucune icône ne lançait/activait quoi que ce soit.
        if (!wasDragging) return;

        // Drag confirmé : fin de geste, aucun Click ne doit suivre (Handled en
        // tunnel suffit ; surtout pas de drapeau _suppressIconClick qui
        // consommerait le prochain clic légitime).
        try { button.ReleaseMouseCapture(); } catch { /* capture déjà relâchée */ }
        e.Handled = true;

        if (button.Tag is not string draggedToken) return;

        // Alignement Custom : pas de réordonnancement — la position ABSOLUE de
        // dépôt dans le Canvas est mémorisée pour ce jeton (seule à gauche OK).
        if (_settings.Alignment == TaskbarAlignment.Custom)
        {
            PersistPlacement(draggedToken, button);
            return;
        }

        // Ordre final : jetons actuels du panneau (jamais réordonné pendant le drag),
        // jeton dragué retiré puis réinséré à la position visée par le marqueur.
        if (_iconsPanel is null) return;
        var tokens = _iconsPanel.Children.OfType<Button>()
            .Select(b => b.Tag as string)
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Select(t => t!)
            .ToList();
        tokens.RemoveAll(t => string.Equals(t, draggedToken, StringComparison.OrdinalIgnoreCase));
        int finalIndex = insertButtonIndex < 0 || startOrdinal < 0
            ? tokens.Count
            : (insertButtonIndex > startOrdinal ? insertButtonIndex - 1 : insertButtonIndex);
        finalIndex = Math.Clamp(finalIndex, 0, tokens.Count);
        tokens.Insert(finalIndex, draggedToken);
        FileLog.Write("taskbar", $"Drag terminé : {draggedToken} indexFinal={finalIndex}");
        PersistIconOrder(tokens);
    }

    private void PersistIconOrder(List<string> tokens)
    {
        if (tokens.Count == 0) return;

        _settings.IconOrder = tokens;

        // L'ordre des épinglés suit le sous-ensemble « pin:… » du nouvel ordre.
        var pinsByToken = new Dictionary<string, PinnedTaskbarApp>(StringComparer.OrdinalIgnoreCase);
        foreach (var pin in _settings.PinnedApps) pinsByToken[PinToken(pin)] = pin;
        var orderedPins = new List<PinnedTaskbarApp>();
        foreach (string token in tokens)
        {
            if (pinsByToken.TryGetValue(token, out var pin) && !orderedPins.Contains(pin))
                orderedPins.Add(pin);
        }
        foreach (var pin in _settings.PinnedApps)
        {
            if (!orderedPins.Contains(pin)) orderedPins.Add(pin);
        }
        _settings.PinnedApps = orderedPins;

        try { PinnedAppsChanged?.Invoke(); }
        catch (Exception ex) { FileLog.Write("taskbar", $"Persistance de l'ordre des icônes échouée : {ex.Message}"); }
        RefreshRunningWindows(force: true);
    }

    /// <summary>
    /// Mémorise la position libre d'une icône (alignement Custom) : position
    /// ABSOLUE actuelle du bouton dans le Canvas (X le long de la barre depuis
    /// son début, Y forcé à 0 = centré verticalement).
    /// </summary>
    private void PersistPlacement(string token, Button button)
    {
        if (_iconsCanvas is null) return;
        bool horizontal = TaskbarGeometry.IsHorizontal(_settings.Position);
        double left = Canvas.GetLeft(button);
        double top = Canvas.GetTop(button);
        if (double.IsNaN(left) || double.IsNaN(top))
        {
            try
            {
                Point origin = button.TranslatePoint(new Point(0, 0), _iconsCanvas);
                if (double.IsNaN(left)) left = origin.X;
                if (double.IsNaN(top)) top = origin.Y;
            }
            catch { return; }
        }

        _settings.IconPlacements ??= new List<IconPlacement>();
        var placement = _settings.IconPlacements.FirstOrDefault(p =>
            string.Equals(p.Token, token, StringComparison.OrdinalIgnoreCase));
        if (placement is null)
        {
            placement = new IconPlacement { Token = token };
            _settings.IconPlacements.Add(placement);
        }
        placement.X = Math.Clamp(horizontal ? left : top, 0, 10000);
        // FORCER Y = 0 (centré verticalement) : l'utilisateur ne positionne que l'axe horizontal.
        placement.Y = 0;
        FileLog.Write("taskbar", $"Placement libre : {token} X={placement.X:0} Y={placement.Y:0} (centré forcé)");

        try { PinnedAppsChanged?.Invoke(); }
        catch (Exception ex) { FileLog.Write("taskbar", $"Persistance du placement échouée : {ex.Message}"); }
        RefreshRunningWindows(force: true);
    }

    /// <summary>Après un drag, le Click du bouton sous-jacent doit être ignoré une fois.</summary>
    private bool ConsumeIconClickSuppression()
    {
        if (!_suppressIconClick) return false;
        _suppressIconClick = false;
        return true;
    }

    // ---------- Aperçus DWM au survol ----------

    private void AttachHover(Button button, List<RunningWindow> windows)
    {
        button.MouseEnter += (_, _) => SchedulePreview(windows, button);
        // MouseMove en filet de sécurité : les boutons sont reconstruits à chaque
        // changement de fenêtres, le MouseEnter initial peut alors être manqué.
        button.MouseMove += (_, _) =>
        {
            if (_pendingPreviewAnchor != button && _currentPreviewAnchor != button)
                SchedulePreview(windows, button);
        };
        button.MouseLeave += (_, _) =>
        {
            // Les boutons sont reconstruits à chaque changement de fenêtres : un
            // MouseLeave peut arriver alors que le curseur est toujours sur la barre
            // (nouveau bouton sous le curseur). Dans ce cas, ne rien annuler.
            Point pos = Mouse.GetPosition(this);
            if (pos.X >= -4 && pos.Y >= -4 && pos.X <= ActualWidth + 4 && pos.Y <= ActualHeight + 4)
                return;
            CancelPendingPreview();
            if (_previews.Count > 0) _previewHideTimer.Start();
        };
    }

    private void SchedulePreview(List<RunningWindow> windows, Button button)
    {
        if (_dragging || _dragButton is not null || windows.Count == 0) return;
        _previewHideTimer.Stop();
        HidePreviews();
        _pendingPreviewWindows = windows;
        _pendingPreviewAnchor = button;
        _previewTimer.Stop();
        _previewTimer.Start();
        FileLog.Write("taskbar", $"Aperçu programmé pour {windows.Count} fenêtre(s) ({windows[0].Title})");
    }

    private void CancelPendingPreview()
    {
        _previewTimer.Stop();
        _pendingPreviewWindows = null;
        _pendingPreviewAnchor = null;
    }

    private void ShowPendingPreview()
    {
        if (_pendingPreviewWindows is { Count: > 0 } && _pendingPreviewAnchor is not null)
        {
            ShowPreview(_pendingPreviewWindows, _pendingPreviewAnchor);
        }
        _pendingPreviewWindows = null;
        _pendingPreviewAnchor = null;
    }

    private void ShowPreview(List<RunningWindow> windows, Button anchor)
    {
        HidePreviews();
        if (!anchor.IsLoaded || anchor.ActualWidth <= 0) return;
        _currentPreviewAnchor = anchor;

        // Position du bouton (centrage horizontal de l'aperçu sur le bouton)
        Point anchorPhysical;
        try { anchorPhysical = anchor.PointToScreen(new Point(0, 0)); }
        catch { return; }

        // Position de la barre (ancrage vertical : juste au-dessus/en-dessous du bord)
        Point barPhysical;
        try { barPhysical = this.PointToScreen(new Point(0, 0)); }
        catch { return; }

        double scale = GetScreenScale();
        double anchorX = anchorPhysical.X / scale;
        double anchorY = anchorPhysical.Y / scale;
        double barX = barPhysical.X / scale;
        double barY = barPhysical.Y / scale;

        double anchorCenterX = anchorX + (anchor.ActualWidth / 2);
        bool horizontal = TaskbarGeometry.IsHorizontal(_settings.Position);
        int count = windows.Count;

        // Taille de chaque carte selon le ratio de sa fenêtre source
        // Pour fenêtres minimisées : utiliser les dimensions en cache (GetWindowRect bogué)
        var sizes = new List<(double Width, double Height)>();
        foreach (var w in windows)
        {
            bool isMinimized = IsIconic(w.Handle);
            int cachedW = 0, cachedH = 0;
            if (isMinimized)
                ThumbnailPreviewWindow.TryGetCachedDimensions(w.Handle, out cachedW, out cachedH);
            sizes.Add(ThumbnailPreviewWindow.ComputeSizeForSource(w.Handle, PreviewWidthDip, PreviewHeightDip, cachedW, cachedH));
        }

        // Calculer la position de départ du groupe (centré sur le bouton)
        double totalWidth = sizes.Sum(s => s.Width) + ((count - 1) * PreviewGapDip);
        double totalHeight = sizes.Max(s => s.Height); // même hauteur pour tous (max)
        double startX = ClampToMonitor(anchorCenterX - (totalWidth / 2), totalWidth, horizontalAxis: true, scale);

        // Position verticale : juste au bord de la barre (pas du bouton)
        double previewTop;
        if (horizontal)
        {
            previewTop = _settings.Position == TaskbarPosition.Bottom
                ? barY - totalHeight - 10  // 10 DIP au-dessus du bord haut de la barre
                : barY + ActualHeight + 10; // 10 DIP en-dessous du bord bas de la barre
        }
        else
        {
            // Barre verticale : à droite/gauche de la barre
            previewTop = ClampToMonitor(anchorCenterX - (totalHeight / 2), totalHeight, horizontalAxis: false, scale);
        }

        double cursorX = startX;
        for (int i = 0; i < count; i++)
        {
            var windowInfo = windows[i];
            var (previewWidth, previewHeight) = sizes[i];
            var preview = new ThumbnailPreviewWindow(windowInfo.Handle, windowInfo.Title, previewWidth, previewHeight);

            double left = cursorX;
            double top = previewTop;

            // Pour barre verticale, ajuster left/top différemment
            if (!horizontal)
            {
                left = _settings.Position == TaskbarPosition.Left
                    ? barX + ActualWidth + 10
                    : barX - previewWidth - 10;
                top = cursorX; // cursorX sert de cursorY ici
            }

            cursorX += previewWidth + PreviewGapDip;

            preview.MouseEnter += (_, _) =>
            {
                _isPointerOverPreview = true;
                _previewHideTimer.Stop();
            };
            preview.MouseLeave += (_, _) =>
            {
                _isPointerOverPreview = false;
                if (_previews.Count > 0) _previewHideTimer.Start();
            };
            preview.MouseLeftButtonDown += (_, _) =>
            {
                RunningWindowTracker.Activate(windowInfo.Handle);
                HidePreviews();
            };
            preview.ShowAt(left, top);
            _previews.Add(preview);
            FileLog.Write("taskbar", $"Aperçu « {windowInfo.Title} » affiché en DIP ({left:0},{top:0}) scale={scale:0.00} size={previewWidth:0}x{previewHeight:0}");
        }
    }

    /// <summary>Borne le départ de l'aperçu au rectangle du moniteur hôte (DIP), pas à l'écran virtuel global (DPI mixtes).</summary>
    private double ClampToMonitor(double value, double size, bool horizontalAxis, double scale)
    {
        double minDip = (horizontalAxis ? _monitorPx.Left : _monitorPx.Top) / scale;
        double monitorSizeDip = (horizontalAxis ? _monitorPx.Width : _monitorPx.Height) / scale;
        double max = minDip + monitorSizeDip - size;
        if (max < minDip) return minDip;
        return Math.Min(Math.Max(value, minDip), max);
    }

    private void HidePreviews()
    {
        foreach (var preview in _previews) preview.Dispose();
        _previews.Clear();
        _isPointerOverPreview = false;
        _currentPreviewAnchor = null;
    }

    /// <summary>Échelle DIP→pixels physiques du moniteur de cette barre (1 si inconnue).</summary>
    private double GetScreenScale()
    {
        try
        {
            var source = PresentationSource.FromVisual(this);
            double scale = source?.CompositionTarget?.TransformToDevice.M11 ?? 0;
            if (scale > 0) return scale;
        }
        catch { /* repli sur l'échelle du moniteur fournie par l'hôte */ }
        return _monitorScale > 0 ? _monitorScale : 1.0;
    }

    internal static bool MatchesPinned(PinnedTaskbarApp pin, RunningWindow window)
    {
        if (string.IsNullOrWhiteSpace(window.IconPath)) return false;
        string target = ResolvePinTarget(pin);
        string normalizedTarget = RunningWindowTracker.NormalizePath(target);
        string normalizedWindow = RunningWindowTracker.NormalizePath(window.IconPath);
        if (string.Equals(normalizedTarget, normalizedWindow, StringComparison.OrdinalIgnoreCase)) return true;

        string? targetFile = System.IO.Path.GetFileName(normalizedTarget);
        string? windowFile = System.IO.Path.GetFileName(normalizedWindow);
        if (!string.IsNullOrWhiteSpace(targetFile) &&
            string.Equals(targetFile, windowFile, StringComparison.OrdinalIgnoreCase)) return true;

        // Troisième niveau : nom de fichier + dossier parent. Utile quand
        // l'exécutable lancé depuis l'éditeur (ex. VS Code depuis VS Code) a
        // un MainModule.FileName légèrement différent (shim, portable,
        // version Insiders, casse, séparateurs) mais reste dans le même dossier.
        string? targetDir = System.IO.Path.GetDirectoryName(normalizedTarget);
        string? windowDir = System.IO.Path.GetDirectoryName(normalizedWindow);
        if (!string.IsNullOrWhiteSpace(targetFile) &&
            !string.IsNullOrWhiteSpace(windowFile) &&
            !string.IsNullOrWhiteSpace(targetDir) &&
            !string.IsNullOrWhiteSpace(windowDir) &&
            string.Equals(targetFile, windowFile, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(System.IO.Path.GetFileName(targetDir), System.IO.Path.GetFileName(windowDir), StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    /// <summary>Cible effective d'un épinglage (résout les .lnk, sans cache de session).</summary>
    internal static string ResolvePinTarget(PinnedTaskbarApp pin)
    {
        if (!string.IsNullOrWhiteSpace(pin.TargetPath)) return pin.TargetPath;
        if (string.Equals(System.IO.Path.GetExtension(pin.Path), ".lnk", StringComparison.OrdinalIgnoreCase))
        {
            if (ShortcutResolver.TryResolve(pin.Path, out string target, out _, out _) && target.Length > 0)
                return target;
        }
        return pin.EffectiveTargetPath;
    }

    private void PinWindow(RunningWindow window)
    {
        string path = window.IconPath ?? "";
        if (string.IsNullOrWhiteSpace(path)) return;
        string normalized = RunningWindowTracker.NormalizePath(path);
        bool already = _settings.PinnedApps.Any(p =>
            string.Equals(RunningWindowTracker.NormalizePath(p.EffectiveTargetPath), normalized, StringComparison.OrdinalIgnoreCase));
        if (already) return;

        string displayName = System.IO.Path.GetFileNameWithoutExtension(path);
        if (string.IsNullOrWhiteSpace(displayName)) displayName = window.Title;
        _settings.PinnedApps.Add(new PinnedTaskbarApp { Path = path, DisplayName = displayName });
        NotifyPinnedAppsChanged();
    }

    private void UnpinApp(PinnedTaskbarApp pin)
    {
        _settings.PinnedApps.Remove(pin);
        NotifyPinnedAppsChanged();
    }

    private void NotifyPinnedAppsChanged()
    {
        try { PinnedAppsChanged?.Invoke(); }
        catch (Exception ex) { FileLog.Write("taskbar", $"Mise à jour des épinglages depuis la barre échouée : {ex.Message}"); }
        RefreshRunningWindows(force: true);
    }

    private void LaunchPinned(PinnedTaskbarApp pin)
    {
        try
        {
            string arguments = "";
            string workingDirectory = "";
            if (string.Equals(System.IO.Path.GetExtension(pin.Path), ".lnk", StringComparison.OrdinalIgnoreCase) &&
                ShortcutResolver.TryResolve(pin.Path, out _, out arguments, out workingDirectory))
            {
                // Le .lnk reste lancé via le shell (il porte arguments et répertoire) ;
                // la résolution sert surtout au rapprochement avec les fenêtres ouvertes.
            }
            if (string.IsNullOrWhiteSpace(workingDirectory))
            {
                string? dir = System.IO.Path.GetDirectoryName(pin.EffectiveTargetPath);
                if (!string.IsNullOrWhiteSpace(dir)) workingDirectory = dir;
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = pin.Path,
                Arguments = arguments,
                WorkingDirectory = workingDirectory,
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            FileLog.Write("taskbar", $"Lancement de « {pin.Path} » échoué : {ex.Message}");
        }
    }

    // ---------- Layout ----------

    private void RebuildLayout()
    {
        HidePreviews();
        CloseTrayFlyout();
        ContentGrid.Children.Clear();
        ContentGrid.RowDefinitions.Clear();
        ContentGrid.ColumnDefinitions.Clear();

        bool horizontal = TaskbarGeometry.IsHorizontal(_settings.Position);

        // Panneau unique : bouton Windows, DeskSphere, Affichage des tâches,
        // épinglés et fenêtres ouvertes vivent ensemble et se glissent-déposent.
        // Alignement Custom : Canvas à positions absolues (aucun flux, aucune
        // ScrollViewer) — l'icône reste exactement où on la dépose, seule à
        // gauche si on veut. Left/Center : flux classique dans ScrollViewer.
        bool freePlacement = _settings.Alignment == TaskbarAlignment.Custom;
        _iconsCanvas = null;
        FrameworkElement iconsContainer;
        if (freePlacement)
        {
            _iconsCanvas = new Canvas
            {
                VerticalAlignment = VerticalAlignment.Stretch,
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            _iconsPanel = _iconsCanvas;
            iconsContainer = _iconsCanvas;
        }
        else
        {
            _iconsPanel = new StackPanel
            {
                Orientation = horizontal ? Orientation.Horizontal : Orientation.Vertical,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = horizontal ? HorizontalAlignment.Left : HorizontalAlignment.Center,
            };
            iconsContainer = _iconsPanel;
        }
        _trayPanel ??= new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Visibility = Visibility.Collapsed,
        };
        _trayPanel.Orientation = horizontal ? Orientation.Horizontal : Orientation.Vertical;
        _traySignature = "\0not-built";

        if (!freePlacement)
        {
            bool centered = _settings.Alignment == TaskbarAlignment.Center;
            var inner = new StackPanel
            {
                Orientation = horizontal ? Orientation.Horizontal : Orientation.Vertical,
                VerticalAlignment = horizontal
                    ? VerticalAlignment.Center
                    : (centered ? VerticalAlignment.Center : VerticalAlignment.Top),
                HorizontalAlignment = horizontal
                    ? (centered ? HorizontalAlignment.Center : HorizontalAlignment.Left)
                    : HorizontalAlignment.Center,
            };
            inner.Children.Add(_iconsPanel);

            var scroller = new ScrollViewer
            {
                Content = inner,
                HorizontalScrollBarVisibility = horizontal ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = horizontal ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto,
                VerticalAlignment = VerticalAlignment.Stretch,
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            iconsContainer = scroller;
        }
        _clock = new TextBlock
        {
            Foreground = Brushes.White,
            FontSize = 11.5,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(6, 0, 6, 0),
        };
        _clock.MouseLeftButtonDown += (_, _) =>
        {
            // L'horloge native ouvre le centre de notifications / calendrier.
            try { NativeTrayService.InvokeClock(_monitorPx); } catch { /* UIA indisponible */ }
        };

        if (horizontal)
        {
            ContentGrid.Margin = new Thickness(8, 2, 8, 2);
            ContentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(iconsContainer, 0);
            ContentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(_trayPanel, 1);
            ContentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(_clock, 2);
            ContentGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        }
        else
        {
            ContentGrid.Margin = new Thickness(2, 8, 2, 8);
            ContentGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            Grid.SetRow(iconsContainer, 0);
            ContentGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(_trayPanel, 1);
            ContentGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(_clock, 2);
            ContentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }

        ContentGrid.Children.Add(iconsContainer);
        ContentGrid.Children.Add(_trayPanel);
        ContentGrid.Children.Add(_clock);
        UpdateClock();
    }

    /// <summary>Bouton Windows : ouvre le vrai menu Démarrer natif (appui sur la touche Win).</summary>
    private Button MakeWindowsButton()
    {
        var button = new Button
        {
            Width = _iconSize,
            Height = _iconSize,
            Margin = new Thickness(2),
            Background = TransparentBrush,
            BorderThickness = new Thickness(0),
            Focusable = false,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Content = BuildWindowsLogo(_iconSize),
            ToolTip = Loc.Get("Taskbar_WindowsTooltip"),
        };
        button.Click += (_, _) =>
        {
            if (ConsumeIconClickSuppression()) return;
            try { SystemInput.OpenStartMenu(); }
            catch (Exception ex) { FileLog.Write("taskbar", $"Menu Démarrer échoué : {ex.Message}"); }
        };
        return button;
    }

    /// <summary>Logo Windows 4 panneaux identique à celui de la barre custom.</summary>
    internal static UIElement BuildWindowsLogo(double iconSize)
    {
        double logoDip = Math.Max(14, iconSize * 0.5);
        var logo = new Grid { Width = logoDip, Height = logoDip };
        var brush = Freeze(new SolidColorBrush(Color.FromRgb(0xF0, 0xF3, 0xFA)));
        for (int row = 0; row < 2; row++)
        {
            for (int col = 0; col < 2; col++)
            {
                var pane = new Border
                {
                    Width = (logoDip - 2) / 2,
                    Height = (logoDip - 2) / 2,
                    Background = brush,
                    CornerRadius = new CornerRadius(1),
                    HorizontalAlignment = col == 0 ? HorizontalAlignment.Left : HorizontalAlignment.Right,
                    VerticalAlignment = row == 0 ? VerticalAlignment.Top : VerticalAlignment.Bottom,
                };
                logo.Children.Add(pane);
            }
        }
        return logo;
    }

    /// <summary>Icône Affichage des tâches (deux fenêtres chevauchantes) identique à la barre custom.</summary>
    internal static UIElement BuildTaskViewIcon(double iconSize)
    {
        double tvDip = Math.Max(16, iconSize * 0.55);
        var icon = new Grid { Width = tvDip, Height = tvDip };
        var back = new Border
        {
            Width = tvDip * 0.62,
            Height = tvDip * 0.62,
            BorderBrush = Brushes.White,
            BorderThickness = new Thickness(1.5),
            Background = Brushes.Transparent,
            CornerRadius = new CornerRadius(2),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
        };
        var front = new Border
        {
            Width = tvDip * 0.62,
            Height = tvDip * 0.62,
            BorderBrush = Brushes.White,
            BorderThickness = new Thickness(1.5),
            Background = Freeze(new SolidColorBrush(Color.FromArgb(150, 255, 255, 255))),
            CornerRadius = new CornerRadius(2),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
        };
        icon.Children.Add(back);
        icon.Children.Add(front);
        return icon;
    }

    private Button MakeTaskViewButton()
    {
        var button = new Button
        {
            Width = _iconSize,
            Height = _iconSize,
            Margin = new Thickness(2),
            Background = TransparentBrush,
            BorderThickness = new Thickness(0),
            Focusable = false,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Content = BuildTaskViewIcon(_iconSize),
            ToolTip = Loc.Get("Taskbar_TaskViewTooltip"),
        };
        button.Click += (_, _) =>
        {
            if (ConsumeIconClickSuppression()) return;
            try { SystemInput.OpenTaskView(); }
            catch (Exception ex) { FileLog.Write("taskbar", $"Affichage des tâches échoué : {ex.Message}"); }
        };
        return button;
    }

    // ---------- Zone de notification intégrée (vrais boutons dans la barre + flyouts DeskSphere) ----------

    /// <summary>Réinitialise les caches pour le nouveau bureau virtuel.</summary>
    /// Le panneau reste visible jusqu'à ce que le tray du bureau courant soit prêt.
    public void ResetTrayAndWindowsCacheForNewDesktop()
    {
        _traySignature = "\0not-built";
        // Quand la barre native est masquée, conserver les éléments UIA déjà lus :
        // leur réénumération peut bloquer sur le pont XAML cloqué d'Explorer.
        if (!_nativeHidden) _cachedTrayButtons.Clear();
        _windowsSignature = "\0not-built";
        RefreshTrayIcons();
        RefreshRunningWindows(force: true);
        _trayRetryTimer.Stop();
        _trayRetryTimer.Start();
    }

    public void RefreshTrayIcons()
    {
        if (_trayPanel is null || !_hasMonitorContext) return;

        // Quand la barre native est cachée, l'UIA sur le pont XAML cloqué peut
        // bloquer ~60 s : on réutilise les boutons déjà construits (qui gardent
        // leurs icônes capturées) plutôt que de ré-interroger l'UIA. Cela permet
        // aussi au tray de persister et de se ré-afficher au changement de bureau
        // virtuel (SetMonitorContext réinitialise la signature puis appelle ici).
        bool nativeHidden = _nativeHidden;
        IReadOnlyList<TrayButtonInfo> uiaButtons;
        if (nativeHidden && _cachedTrayButtons.Count > 0)
        {
            uiaButtons = _cachedTrayButtons;
        }
        else
        {
            try { uiaButtons = NativeTrayService.GetButtons(_monitorPx); }
            catch (Exception ex)
            {
                FileLog.Write("taskbar", $"Énumération tray échouée : {ex.Message}");
                return;
            }
            _cachedTrayButtons = uiaButtons.ToList();
        }

        // Mode « toutes les icônes alignées » : pas de chevron de débordement.
        if (_settings.HiddenIconsMode == HiddenIconsMode.ShowAllIcons)
            uiaButtons = uiaButtons.Where(b => ClassifyTrayButton(b) != TrayKind.Hidden).ToList();

        // Complément registre : icônes de débordement (Docker Desktop, pilotes
        // graphiques…) que l'UIA ne trouve pas toujours dans le pont XAML.
        // Filtrage vivant (exe existant + processus en cours) + dédup par exe :
        // évite d'afficher ~77 entrées historiques en glyphes-littéraux.
        var registryButtons = NativeTrayService.GetRegistryButtons();
        var uiaNames = new HashSet<string>(uiaButtons.Select(b => b.Name), StringComparer.OrdinalIgnoreCase);
        var allButtonsRaw = uiaButtons
            .Concat(registryButtons.Where(b => !uiaNames.Contains(b.Name)))
            .ToList();

        // Enrichissement flou : les boutons UIA sans chemin exe peuvent correspondre
        // à une entrée registre sous un nom différent (ex. "copilotapp" vs " Copilot",
        // "Intel Graphics Software" vs "Intel® Graphics Software"). On leur assigne le
        // chemin exe du registre pour permettre la déduplication par chemin exe.
        for (int i = 0; i < allButtonsRaw.Count; i++)
        {
            var b = allButtonsRaw[i];
            if (string.IsNullOrWhiteSpace(b.ExecutablePath))
            {
                var exe = ResolveExePathFuzzy(b.Name, registryButtons);
                if (exe is not null)
                    allButtonsRaw[i] = b with { ExecutablePath = exe };
            }
        }

        var allButtons = allButtonsRaw
            // Déduplication par nom : même nom → une seule entrée (préférer hydratée avec exe).
            .GroupBy(b => b.Name ?? "", StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderByDescending(b => !string.IsNullOrWhiteSpace(b.ExecutablePath) ? 1 : 0)
                          .ThenByDescending(b => !string.IsNullOrWhiteSpace(b.ExecutablePath) ? 1 : 0)
                          .First())
            // Déduplication par chemin exe : même exe sous des noms différents → une seule entrée.
            .GroupBy(b => !string.IsNullOrWhiteSpace(b.ExecutablePath)
                ? $"exe:{b.ExecutablePath}"
                : $"name:{NormalizeTrayName(b.Name)}", StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderByDescending(b => !string.IsNullOrWhiteSpace(b.ExecutablePath) ? 1 : 0)
                          .ThenByDescending(b => !string.IsNullOrWhiteSpace(b.ExecutablePath) ? 1 : 0)
                          .First())
            .ToList();

        bool showHiddenArea = _settings.HiddenIconsMode == HiddenIconsMode.ShowHiddenArea;
        // Noms normalisés des icônes non promues (zone cachée) selon le registre :
        // sert à filtrer aussi les boutons UIA dont IsPromoted n'est pas renseigné.
        var hiddenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in registryButtons)
            if (r.IsPromoted == 0 && !string.IsNullOrWhiteSpace(r.Name))
                hiddenNames.Add(NormalizeTrayName(r.Name));
        bool hasOverflowButtons = allButtons.Any(b => b.IsOverflow);
        bool hasRegistryHidden = registryButtons.Any(b => b.IsPromoted == 0);
        bool hasUiAChevron = uiaButtons.Any(b => ClassifyTrayButton(b) == TrayKind.Hidden);
        bool addSyntheticChevron = showHiddenArea && !hasUiAChevron;

        // Mode « cercle unique » : les cartes réseau/son/batterie disparaissent de
        // la zone visible, remplacées par le bouton synthétique Quick Settings.
        // Si le cercle est limité à l'écran principal, les autres moniteurs
        // conservent leurs cartes séparées.
        bool circleHidesCards = _settings.QuickSettingsMode == QuickSettingsMode.Circle
            && (_settings.QuickSettingsShowOnAllMonitors || _isPrimaryMonitor);
        var panelButtons = allButtons
            .Where(b => !(circleHidesCards && IsTrayCard(b)))
            // Les icônes de débordement restent derrière le chevron : elles ne
            // doivent pas être rendues dans la zone visible (écran secondaire).
            .Where(b => !(showHiddenArea && b.IsOverflow))
            // En mode « zone icônes cachées », les icônes du registre (complément)
            // restent derrière le chevron comme nativement dans Win 11 :
            // seules les icônes exposées par l'UIA (promues) s'affichent en ligne.
            .Where(b => !(showHiddenArea && b.IsRegistryOnly))
            // Icônes marquées cachées dans le registre mais absentes du pont UIA :
            // elles restent dans la zone cachée, jamais rendues à l'écran.
            .Where(b => !(showHiddenArea && b.IsRegistryOnly && b.IsPromoted == 0))
            .ToList();
        FileLog.Write("taskbar", $"Tray : QS={_settings.QuickSettingsMode} scopeAll={_settings.QuickSettingsShowOnAllMonitors} primary={_isPrimaryMonitor} cartesMasquees={circleHidesCards} all={allButtons.Count} panel={panelButtons.Count} overflow={hasOverflowButtons} regHidden={hasRegistryHidden} chevron={hasUiAChevron} chevronSynth={addSyntheticChevron}");

        // Chevron synthétique de repli : si l'UIA n'a pas exposé le bouton
        // « afficher les icônes cachées » (barre native déjà cachée, premier
        // lancement, pont XAML indisponible, moniteur secondaire), ajouter un
        // chevron DeskSphere qui ouvre le flyout des icônes cachées sans
        // réactiver la barre native. Uniquement en mode « zone icônes cachées ».
        if (addSyntheticChevron)
        {
            panelButtons.Add(new TrayButtonInfo(
                Loc.Get("Taskbar_HiddenIcons"),
                "SystemTray.RegistryOnly",
                default,
                default,
                IntPtr.Zero,
                null,
                0)
            {
                IsRegistryOnly = true,
            });
        }

        // Icône synthétique Quick Settings : cercle qui ouvre le panneau
        // Quick Settings de Windows 11 (Win+A) depuis la zone de notification custom.
        // Uniquement en mode « cercle unique » (Circle) ; le mode « cartes »
        // laisse les icônes réseau/son/batterie séparées.
        if (circleHidesCards)
        {
            panelButtons.Add(new TrayButtonInfo(
                Loc.Get("Tooltip_QuickSettings"),
                "SystemTray.QuickSettings",
                default,
                default,
                IntPtr.Zero,
                null,
                0)
            {
                IsRegistryOnly = true,
            });
        }

        // L'icône DeskSphere (app en cours d'exécution) reste masquée quand même
        // dans l'énumération système : on l'ajoute comme bouton synthétique uniquement
        // en zone « icônes cachées » activée, pour qu'elle soit toujours visible.
        bool showDeskSphereTray = _settings.HiddenIconsMode == HiddenIconsMode.ShowHiddenArea;

        // Liste complète (y compris les cartes masquées en mode cercle et
        // les icônes de débordement/cachées) utilisée par l'aperçu : celui-ci
        // filtre selon les réglages EN ATTENTE, donc la liste doit toujours
        // contenir toutes les icônes, y compris celles masquées par le chevron.
        var validKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var b in allButtons)
        {
            if (IsDeskSphereTrayIcon(b) || IsActionCenterTrayButton(b)) continue;
            if (ClassifyTrayButton(b) == TrayKind.Hidden) continue;
            validKeys.Add(TrayIconCacheKey(b));
        }
        foreach (var key in _fullTrayIconByKey.Keys.Where(k => !validKeys.Contains(k)).ToList())
            _fullTrayIconByKey.Remove(key);
        foreach (var b in allButtons)
        {
            if (IsDeskSphereTrayIcon(b) || IsActionCenterTrayButton(b)) continue;
            if (ClassifyTrayButton(b) == TrayKind.Hidden) continue;
            var key = TrayIconCacheKey(b);
            if (_fullTrayIconByKey.ContainsKey(key)) continue;
            var kind = ClassifyTrayButton(b);
            var hiddenZone = b.IsOverflow || (b.IsRegistryOnly && b.IsPromoted == 0);
            ImageSource? preloaded = null;
            if (hiddenZone)
            {
                // Icône déjà hydratée (capture faite pendant que la popup
                // overflow était ouverte) : utiliser l'icône en cache, ne PAS
                // retenter une capture sur la fenetre deoverflow maintenant fermee
                // (renverrait un ecran noir / une mauvaise image).
                var keyCheck = TrayIconCacheKey(b);
                if (false && _trayIconCache.TryGetValue(keyCheck, out var cachedIcon))
                {
                    preloaded = cachedIcon;
                }
                else if (b.IsRegistryOnly && b.IconSnapshot is { Length: > 0 })
                    preloaded = DecodeIconSnapshot(b.IconSnapshot);
                else if (!b.IsRegistryOnly && b.SourceHandle != IntPtr.Zero)
                {
                    // Snapshot registre d'abord (vrai PNG), puis capture de la
                    // fenêtre de débordement en repli (une seule fois par entrée).
                    byte[]? snapshot = null;
                    try
                    {
                        snapshot = NativeTrayService.GetRegistryButtons()
                            .FirstOrDefault(r => string.Equals(r.Name, b.Name, StringComparison.OrdinalIgnoreCase))?.IconSnapshot;
                    }
                    catch { }
                    if (snapshot is { Length: > 0 })
                        preloaded = DecodeIconSnapshot(snapshot);
                    else
                    {
                        try
                        {
                            var overflowBitmap = TrayIconCapture.CaptureTrayWindow(b.SourceHandle);
                            preloaded = overflowBitmap is null
                                ? null
                                : TrayIconCapture.Crop(overflowBitmap, b.PhysicalRect, b.SourceHandle);
                        }
                        catch { }
                    }
                }
            }
            _fullTrayIconByKey[key] = new TrayPreviewIcon(
                preloaded,
                kind == TrayKind.Battery,
                kind == TrayKind.Battery ? null : FallbackGlyph(b),
                24,
                24,
                null,
                kind,
                hiddenZone);
        }

        string signature = string.Join("|", panelButtons.Select(b => b.Name).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n, StringComparer.OrdinalIgnoreCase));
        if (showDeskSphereTray) signature += "|ds:tray";
        signature += $"|qs={_settings.QuickSettingsMode}|scope={_settings.QuickSettingsShowOnAllMonitors}|primary={_isPrimaryMonitor}";
        if (signature == _traySignature) return;
        // Aucun bouton trouvé (ex : Shell_TrayWnd du nouveau bureau pas encore
        // prêt après un changement de bureau virtuel) : ne pas vider le panneau
        // ni figer la signature vide — garder l'état actuel et retenter
        // (timer 1 s / 4 s).
        if (panelButtons.Count == 0) return;
        // Le shell peut exposer momentanément uniquement les entrées registre
        // pendant qu'il reconstruit son pont XAML sur le bureau entrant.
        if (_traySignature == "\0not-built" && _trayPanel.Children.Count > 0 && uiaButtons.Count == 0)
            return;
        _traySignature = signature;

        _trayPanel.Children.Clear();
        _trayPanel.Visibility = panelButtons.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (panelButtons.Count == 0)
        {
            CloseTrayFlyout();
            return;
        }

        bool horizontal = TaskbarGeometry.IsHorizontal(_settings.Position);
        double crossSize = Math.Min(44, Math.Max(32, _settings.EffectiveHeightDip - 10));

        // Sources d'icône, par ordre : PrintWindow hors écran (noir sur la surface
        // XAML de Windows 11, repli ci-dessous), cache de bitmaps capturés via
        // miniatures DWM transitoires photographiées puis fermées,
        // IconSnapshot PNG (registre), glyphe textuel en dernier recours.
        // La fenêtre de capture est celle de la barre visible, jamais une fenêtre
        // de débordement (qui peut être cloquée/fermée : les boutons hydratés
        // utilisent leur icône en cache à la place).
        BitmapSource? trayBitmap = null;
        IntPtr trayWindow = panelButtons.FirstOrDefault(b => b.SourceHandle != IntPtr.Zero && !b.IsOverflow)?.SourceHandle ?? IntPtr.Zero;
        if (trayWindow != IntPtr.Zero && !nativeHidden)
            trayBitmap = TrayIconCapture.CaptureTrayWindow(trayWindow);

        var pendingCapture = new List<(Button Button, TrayButtonInfo Info, string Key)>();

        // Snapshot PNG du registre indexé par chemin exe : toujours préféré
        // à une capture d'écran ou une icône hydratée (vrai rendu, pas de perte
        // de qualité). Sert pour FortiClient, Bluetooth, Copilot, DSATray, etc.
        var exeToSnapshot = registryButtons
            .Where(b => !string.IsNullOrWhiteSpace(b.ExecutablePath) && b.IconSnapshot is { Length: > 0 })
            .ToDictionary(b => b.ExecutablePath!, b => b.IconSnapshot!, StringComparer.OrdinalIgnoreCase);

        foreach (var trayButton in panelButtons)
        {
            // Icône DeskSphere : elle est déjà le bouton Démarrer de la barre principale
            // et/ou réapparaît dans les icônes cachées quand l'app est fermée. On ne la
            // laisse pas dans la zone de notification visible (elle coupe les icônes
            // voisines, ex. la batterie).
            if (IsDeskSphereTrayIcon(trayButton)) continue;

            // Icône "Action Center" / centre de notifications (cloche) : supprimée
            // de la zone de notification custom. Le clic sur n'importe quelle icône
            // de notification ouvre le panel notifications (Win+N).
            if (IsActionCenterTrayButton(trayButton))
                continue;

            double alongDip;
            if (trayButton.IsRegistryOnly)
            {
                alongDip = 32; // pas de rect physique : taille par défaut
            }
            else
            {
                alongDip = Math.Clamp(trayButton.PhysicalRect.Width / _monitorScale, 28, 44);
            }
            var button = new Button
            {
                Width = horizontal ? alongDip : crossSize,
                Height = horizontal ? crossSize : alongDip,
                Margin = new Thickness(1),
                Background = TransparentBrush,
                BorderThickness = new Thickness(0),
                Focusable = false,
                ToolTip = trayButton.Name,
                Tag = trayButton.IsRegistryOnly ? "registry" : null,
            };

            string cacheKey = TrayIconCacheKey(trayButton);
            BitmapSource? icon = null;

            // Priorité absolue : snapshot PNG du registre par chemin exe (vrai
            // rendu, jamais une capture d'écran dégradée ni une icône hydratée
            // floue). Couvre FortiClient, Bluetooth, Copilot, DSATray, etc.
            if (!string.IsNullOrWhiteSpace(trayButton.ExecutablePath) &&
                exeToSnapshot.TryGetValue(trayButton.ExecutablePath, out var regSnapshot))
            {
                try
                {
                    using var ms = new MemoryStream(regSnapshot);
                    var image = new BitmapImage();
                    image.BeginInit();
                    image.CacheOption = BitmapCacheOption.OnLoad;
                    image.StreamSource = ms;
                    image.EndInit();
                    image.Freeze();
                    icon = image;
                    _trayIconCache[cacheKey] = icon;
                }
                catch { /* snapshot illisible : repli ci-dessous */ }
            }

            if (icon is null && trayButton.IsRegistryOnly)
            {
                // Icône registre-only : dessiner le snapshot PNG du registre
                // (vrai rendu, pas un glyphe littéral).
                if (trayButton.IconSnapshot is { Length: > 0 })
                {
                    try
                    {
                        using var ms = new MemoryStream(trayButton.IconSnapshot);
                        var image = new BitmapImage();
                        image.BeginInit();
                        image.CacheOption = BitmapCacheOption.OnLoad;
                        image.StreamSource = ms;
                        image.EndInit();
                        image.Freeze();
                        icon = image;
                        _trayIconCache[cacheKey] = icon;
                    }
                    catch { /* snapshot illisible : repli glyphe ci-dessous */ }
                }
            }
            else if (false && _trayIconCache.TryGetValue(cacheKey, out var hydratedIcon))
            {
                // Icône de débordement hydratée : utiliser le bitmap capturé
                // pendant que le pop-up était ouvert (sa fenêtre est fermée).
                icon = hydratedIcon;
            }
            else if (trayBitmap is not null)
            {
                icon = TrayIconCapture.Crop(trayBitmap, trayButton.PhysicalRect, trayButton.SourceHandle);
            }
            // Fallback : PrintWindow sur une île XAML Windows 11 renvoie souvent
            // un bitmap noir. Capturer directement les pixels écran au rect
            // physique du bouton (BitBlt) donne le rendu composé réel.
            if (icon is null && trayButton.SourceHandle != IntPtr.Zero && !trayButton.IsRegistryOnly)
            {
                var pr = trayButton.PhysicalRect;
                var screenCapture = TrayIconCapture.CaptureScreenRect(pr.Left, pr.Top, pr.Width, pr.Height);
                if (screenCapture is not null)
                {
                    icon = TrayIconCapture.CenterSquare(screenCapture);
                    _trayIconCache[cacheKey] = icon;
                }
            }
            else if (icon is null && _trayIconCache.TryGetValue(cacheKey, out var cachedIcon))
            {
                icon = cachedIcon;
            }

            // Icônes UIA non capturées : capture asynchrone.
            if (icon is null && !trayButton.IsRegistryOnly)
                pendingCapture.Add((button, trayButton, cacheKey));

            // Mise à jour de la liste complète (y compris cartes masquées en mode
            // cercle et icônes de débordement) avec l'icône réellement résolue.
            if (_fullTrayIconByKey.TryGetValue(cacheKey, out var fullIcon))
            {
                var hiddenZone = trayButton.IsOverflow || (trayButton.IsRegistryOnly && trayButton.IsPromoted == 0);
                _fullTrayIconByKey[cacheKey] = new TrayPreviewIcon(
                    icon,
                    fullIcon.IsBattery,
                    fullIcon.IsBattery ? null : FallbackGlyph(trayButton),
                    24,
                    24,
                    null,
                    fullIcon.Kind,
                    hiddenZone);
            }

            // Icône batterie dédiée : jauge de niveau + indicateur de charge, à fond transparent.
            // Le glyphe est rendu dans un Canvas de la taille exacte du bouton (jamais
            // plus large que lui) pour éviter un rognage côté zone de notification.
            var captured = trayButton;
            var kind = ClassifyTrayButton(captured);
            button.Content = kind == TrayKind.Battery
                ? BuildBatteryIcon(SystemStatusService.GetBattery(), button.Width, button.Height)
                : icon is not null
                    ? new Image { Source = icon, Width = 24, Height = 24, Stretch = Stretch.Uniform }
                    : new TextBlock
                    {
                        Text = FallbackGlyph(trayButton),
                        FontSize = 15,
                        Foreground = Brushes.White,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                    };

            // Marqueur pour que l'aperçu (qui lit ce panneau) sache distinguer les
            // boutons synthétiques chevron / cercle Quick Settings des vraies icônes.
            if (kind == TrayKind.Hidden)
                button.Tag = "ds:chevron";
            else if (kind == TrayKind.QuickSettings
                     && captured.IsRegistryOnly && captured.SourceHandle == IntPtr.Zero
                     && string.Equals(captured.Name, Loc.Get("Tooltip_QuickSettings"), StringComparison.Ordinal))
                button.Tag = "ds:qs";

            button.Click += (_, _) => OnTrayButtonLeft(captured, kind, button);
            var isHydratedOverflow = captured.IsOverflow && false;
            if (!IsDeskSphereTrayIcon(captured) && !isHydratedOverflow)
                button.MouseRightButtonDown += (_, _) => SyntheticTrayClick(captured, rightButton: true);
            // Icône de débordement hydratée : menu contextuel de remplacement
            // "Ouvrir l'application" (sans rouvrir la popup native des icônes
            // cachées). Tente d'abord l'activation par chemin exe, puis fait un
            // clic sur le vrai bouton natif via la popup rouverte si l'exe est
            // indisponible.
            else if (isHydratedOverflow)
            {
                var ctxMenu = new ContextMenu();
                var openItem = new MenuItem { Header = Loc.Get("Taskbar_OpenApp") };
                openItem.Click += (_, _) =>
                {
                    CloseTrayFlyout();
                    string? exePath = captured.ExecutablePath;
                    if (string.IsNullOrWhiteSpace(exePath))
                        exePath = NativeTrayService.ResolveExecutablePathByName(captured.Name);
                    if (string.IsNullOrWhiteSpace(exePath) && _trayIconCache.TryGetValue(cacheKey, out var cachedIcon))
                        exePath = NativeTrayService.ResolveExecutablePathForIcon(cachedIcon, RegistryIconIndex.Value, captured.Name);
                    if (string.IsNullOrWhiteSpace(exePath))
                    {
                        FileLog.Write("taskbar", $"Ouvrir icône cachée : exe introuvable pour '{captured.Name}', repli popup");
                        _ = ReopenAndClickHydratedAsync(captured);
                        return;
                    }
                    FileLog.Write("taskbar", $"Ouvrir icône cachée : '{captured.Name}' -> {exePath}");
                    if (!ActivateExecutablePath(exePath))
                        FileLog.Write("taskbar", $"Ouvrir icône cachée : activation échouée pour {exePath}");
                };
                ctxMenu.Items.Add(openItem);
                button.ContextMenu = ctxMenu;
            }
            // Menu contextuel pour les icônes registry-only : ouvre le processus
            // associé via son chemin exe (sans passer par la barre native / UIA).
            if (IsDeskSphereTrayIcon(captured))
            {
                var ctxMenu = new ContextMenu();
                var openItem = new MenuItem { Header = Loc.Get("Taskbar_OpenApp") };
                openItem.Click += (_, _) =>
                {
                    CloseTrayFlyout();
                    FileLog.Write("taskbar", "Action Ouvrir depuis l'icône DeskSphere du tray custom");
                    StartRequested?.Invoke();
                };
                ctxMenu.Items.Add(openItem);
                button.ContextMenu = ctxMenu;
            }
            else if (trayButton.IsRegistryOnly && !captured.ClassName.Contains("QuickSettings"))
            {
                var ctxMenu = new ContextMenu();
                var openItem = new MenuItem { Header = Loc.Get("Taskbar_OpenApp") };
                openItem.Click += (_, _) =>
                {
                    CloseTrayFlyout();
                    if (!string.IsNullOrWhiteSpace(captured.ExecutablePath))
                        ActivateTrayApplication(captured.ExecutablePath);
                };
                ctxMenu.Items.Add(openItem);
                button.ContextMenu = ctxMenu;
            }
            _trayPanel.Children.Add(button);
        }

        // Icône DeskSphere toujours visible dans la zone de notification quand
        // l'app est en cours d'exécution et que la zone « icônes cachées » est
        // activée (remplace l'entrée système masquée, avec le logo applicatif).
        if (showDeskSphereTray)
            AddDeskSphereTrayIcon();

        if (pendingCapture.Count > 0)
        {
            var pending = pendingCapture;
            Dispatcher.BeginInvoke(new Action(() => CaptureTrayIconsAsync(pending)), DispatcherPriority.Loaded);
        }


    }

    /// <summary>
    /// Ouvre le pop-up natif des icônes cachées (via le chevron) et le positionne
    /// sur la barre. Partagé par le clic sur le chevron et l'hydratation de l'aperçu.
    /// </summary>
    private async Task OpenHiddenPopupAsync(TrayButtonInfo chevron)
    {
        int thicknessPx = Math.Max(1, (int)Math.Round(_settings.EffectiveHeightDip * _monitorScale));
        PixelRect barRect = TaskbarGeometry.ComputeBarRect(_monitorPx, _settings.Position, thicknessPx, _settings.LengthPercent);

        bool invoked = false;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                await Task.Delay(500);
                var invokeTask = Task.Run(() => NativeTrayService.InvokeByName(chevron.Name, _monitorPx));
                var completed = await Task.WhenAny(invokeTask, Task.Delay(1500));
                if (completed == invokeTask) { invoked = await invokeTask; break; }
            }
            catch { /* prochaine tentative */ }
        }

        if (!invoked)
            FileLog.Write("taskbar", "InvokeByName du chevron non résolu après 3 essais; positionnement direct de la bulle");

        for (int attempt = 0; attempt < 20; attempt++)
        {
            await Task.Delay(100);
            try
            {
                if (!NativeTrayService.PositionOverflowWindow(_monitorPx, barRect, _settings.Position)) continue;
                for (int settle = 0; settle < 4; settle++)
                {
                    await Task.Delay(120);
                    NativeTrayService.PositionOverflowWindow(_monitorPx, barRect, _settings.Position);
                }
                return;
            }
            catch (Exception ex)
            {
                FileLog.Write("taskbar", $"Placement de la bulle d'icônes cachées essai {attempt + 1} échoué : {ex.Message}");
                continue;
            }
        }
        FileLog.Write("taskbar", "Bulle native des icônes cachées ouverte mais fenêtre non repositionnable");
    }

    /// <summary>
    /// Ouvre la bulle native des icônes cachées au clic sur le chevron (UIA ou
    /// synthétique). Si l'InvokeByName échoue, la bulle est positionnée directement
    /// (Explorer la crée si besoin).
    /// </summary>
    private async void OpenNativeHiddenIcons(TrayButtonInfo button)
    {
        CloseTrayFlyout();
        await OpenHiddenPopupAsync(button);
    }

    /// <summary>
    /// Ferme la bulle native des icônes cachées (WM_CLOSE sur la fenêtre
    /// OverflowXamlIsland / NotifyIconOverflowWindow intersectant le moniteur).
    /// </summary>
    private void CloseOverflowWindow()
    {
        EnumWindows((hwnd, _) =>
        {
            var cls = new StringBuilder(128);
            GetClassName(hwnd, cls, cls.Capacity);
            string className = cls.ToString();
            bool isOverflow = className.Contains("OverflowXamlIsland", StringComparison.OrdinalIgnoreCase)
                || string.Equals(className, "NotifyIconOverflowWindow", StringComparison.OrdinalIgnoreCase);
            if (!isOverflow) return true;
            if (GetWindowRect(hwnd, out Win32Rect rect))
            {
                int left = Math.Max(rect.Left, _monitorPx.Left);
                int top = Math.Max(rect.Top, _monitorPx.Top);
                int right = Math.Min(rect.Right, _monitorPx.Right);
                int bottom = Math.Min(rect.Bottom, _monitorPx.Bottom);
                if (right > left && bottom > top)
                    PostMessage(hwnd, 0x0010 /* WM_CLOSE */, IntPtr.Zero, IntPtr.Zero);
            }
            return true;
        }, IntPtr.Zero);
    }


    /// <summary>
    /// Clic sur une icône de débordement hydratée (pop-up fermé) : réouvre le
    /// pop-up natif, localise l'icône à sa position réelle, clique dessus, puis
    /// laisse Explorer fermer la bulle.
    /// </summary>
    private async Task ReopenAndClickHydratedAsync(TrayButtonInfo captured)
    {
        HidePreviews();
        CloseTrayFlyout();

        var chevron = _cachedTrayButtons.FirstOrDefault(b => ClassifyTrayButton(b) == TrayKind.Hidden && !b.IsOverflow)
            ?? _cachedTrayButtons.FirstOrDefault(b => ClassifyTrayButton(b) == TrayKind.Hidden);
        if (chevron is null)
        {
            FileLog.Write("taskbar", $"Clic icône cachée hydratée : chevron introuvable ({captured.Name})");
            return;
        }

        await OpenHiddenPopupAsync(chevron);

        TrayButtonInfo? fresh = null;
        for (int attempt = 0; attempt < 20; attempt++)
        {
            await Task.Delay(120);
            try
            {
                var buttons = NativeTrayService.GetButtons(_monitorPx);
                fresh = buttons.FirstOrDefault(b => b.IsOverflow
                    && string.Equals(b.Name, captured.Name, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(b.ClassName, captured.ClassName, StringComparison.Ordinal));
                if (fresh is not null) break;
            }
            catch (Exception ex)
            {
                FileLog.Write("taskbar", $"Recherche icône cachée après clic échouée : {ex.Message}");
            }
        }

        if (fresh is null)
        {
            CloseOverflowWindow();
            FileLog.Write("taskbar", $"Clic icône cachée hydratée : bouton actualisé introuvable ({captured.Name})");
            return;
        }

        _restoreAfterSyntheticClick = IsVisible;
        try { Hide(); } catch { /* déjà masquée */ }
        int cx = (fresh.PhysicalRect.Left + fresh.PhysicalRect.Right) / 2;
        int cy = (fresh.PhysicalRect.Top + fresh.PhysicalRect.Bottom) / 2;
        try { SystemInput.ClickAt(cx, cy, false); }
        catch (Exception ex) { FileLog.Write("taskbar", $"Clic icône cachée échoué : {ex.Message}"); }
        _syntheticRestoreTimer.Stop();
        _syntheticRestoreTimer.Start();
        // Le clic sur l'icône ferme normalement la bulle ; on ne la referme pas
        // pour éviter de la rouvrir avec un second Invoke du chevron.
    }

    /// <summary>
    /// Affiche le menu contextuel natif d'une icône de débordement hydratée, sans
    /// rouvrir la popup native des icônes cachées. Utilise IUIAutomationElement3.
    /// ShowContextMenu() sur l'élément UIA de l'icône dans la fenêtre de débordement
    /// (qui reste cachée).
    /// </summary>
    private async Task ShowHydratedIconContextMenu(TrayButtonInfo captured)
    {
        HidePreviews();
        CloseTrayFlyout();

        bool shown = NativeTrayService.ShowOverflowIconContextMenu(_monitorPx, captured.Name);
        if (!shown)
        {
            FileLog.Write("taskbar", $"Menu contextuel natif introuvable pour {captured.Name}");
        }
    }

    /// <summary>
    /// Bouton synthétique « DeskSphere » (logo applicatif) dans la zone de
    /// notification, affiché quand l'app est en cours d'exécution et que la zone
    /// « icônes cachées » est activée. Clic = ramener/ouvrir DeskSphere.
    /// </summary>
    private void AddDeskSphereTrayIcon()
    {
        double size = Math.Min(44, Math.Max(32, _settings.EffectiveHeightDip - 10));
        var button = new Button
        {
            Width = size,
            Height = size,
            Margin = new Thickness(1),
            Background = TransparentBrush,
            BorderThickness = new Thickness(0),
            Focusable = false,
            Tag = "ds:desksphere",
        };

        ImageSource? icon = null;
        try
        {
            var bmp = new BitmapImage(new Uri("pack://application:,,,/Resources/icon.png"));
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            icon = bmp;
        }
        catch { /* repli glyphe ci-dessous */ }

        button.Content = icon is not null
            ? new Image { Source = icon, Width = 24, Height = 24, Stretch = Stretch.Uniform }
            : new TextBlock
            {
                Text = "◆",
                FontSize = 14,
                Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };

        button.Click += (_, _) =>
        {
            CloseTrayFlyout();
            FileLog.Write("taskbar", "Clic sur l'icône DeskSphere du tray custom (synthétique)");
            StartRequested?.Invoke();
        };

        var ctxMenu = new ContextMenu();
        var openItem = new MenuItem { Header = Loc.Get("Taskbar_OpenApp") };
        openItem.Click += (_, _) =>
        {
            CloseTrayFlyout();
            StartRequested?.Invoke();
        };
        ctxMenu.Items.Add(openItem);
        button.ContextMenu = ctxMenu;
        _trayPanel.Children.Add(button);
    }

    /// <summary>
    /// Icônes réellement affichées dans la zone de notification de la barre custom,
    /// pour l'aperçu bureau (mêmes bitmaps / batterie, pas de double énumération UIA).
    /// </summary>
    public sealed record TrayPreviewIcon(
        ImageSource? Icon,
        bool IsBattery,
        string? Glyph = null,
        double Width = 24,
        double Height = 24,
        string? SyntheticKind = null,
        TrayKind? Kind = null,
        bool IsHiddenZone = false);

    internal IReadOnlyList<TrayPreviewIcon> GetTrayPreviewIcons()
    {
        var result = new List<TrayPreviewIcon>();
        if (_trayPanel is null) return result;

        foreach (var child in _trayPanel.Children.OfType<Button>())
        {
            double w = child.Width > 0 ? child.Width : 24;
            double h = child.Height > 0 ? child.Height : 24;
            string? synthetic = child.Tag as string;
            string? syntheticKind = synthetic switch
            {
                "ds:chevron" => "chevron",
                "ds:qs" => "qs",
                "ds:desksphere" => "desksphere",
                _ => null,
            };
            switch (child.Content)
            {
                case Image img when img.Source is not null:
                    result.Add(new TrayPreviewIcon(img.Source, false, null, w, h, syntheticKind));
                    break;
                case Canvas:
                    result.Add(new TrayPreviewIcon(null, true, null, w, h, syntheticKind));
                    break;
                case TextBlock tb:
                    result.Add(new TrayPreviewIcon(null, false, tb.Text, w, h, syntheticKind));
                    break;
            }
        }

        return result;
    }

    /// <summary>
    /// Toutes les icônes tray réellement présentes, y compris celles masquées
    /// temporairement par le mode « cercle unique ». L'aperçu utilise cette liste
    /// pour retrouver les cartes dès que le mode passe en « Cartes ».
    /// </summary>
    internal IReadOnlyList<TrayPreviewIcon> GetFullTrayPreviewIcons() => _fullTrayIconByKey.Values.ToList();

    private static bool IsActionCenterTrayButton(TrayButtonInfo button)
    {
        var name = (button.Name ?? "").ToLowerInvariant();
        return name.Contains("actioncenter") || name.Contains("centre de notifications");
    }

    private static bool IsTrayCard(TrayButtonInfo button)
    {
        var kind = ClassifyTrayButton(button);
        return kind is TrayKind.Volume or TrayKind.Battery or TrayKind.Network;
    }

    private static string TrayIconCacheKey(TrayButtonInfo button)
    {
        // Les chiffres varient sans changer l'icône (volume « 77 % »…) : les retirer.
        var name = new string((button.Name ?? "").Where(c => !char.IsDigit(c)).ToArray());
        return $"{button.ClassName}|{name}|{button.PhysicalRect.Width}x{button.PhysicalRect.Height}";
    }

    /// <summary>
    /// Capture les icônes tray manquantes : une miniature DWM du bouton natif est
    /// affichée une fraction de seconde exactement à la place du bouton DeskSphere,
    /// photographiée (BitBlt), puis fermée et remplacée par le bitmap dans le bouton.
    /// État final : boutons intégrés, aucune fenêtre superposée.
    /// </summary>
    private async void CaptureTrayIconsAsync(List<(Button Button, TrayButtonInfo Info, string Key)> pending)
    {
        try
        {
            foreach (var (button, info, key) in pending)
            {
                if (!IsVisible)
                {
                    _traySignature = "\0not-built";
                    return;
                }
                if (button.Parent != _trayPanel || !button.IsLoaded || button.ActualWidth <= 0) continue;

                double scale = GetScreenScale();
                Rect dipRect;
                try { dipRect = GetElementScreenDipRect(button); }
                catch { continue; }

                var rel = info.SourceRectRelative;
                var clone = new ThumbnailPreviewWindow(
                    info.SourceHandle, info.Name, dipRect.Width, dipRect.Height,
                    trayMode: true, rel.Left, rel.Top, rel.Right, rel.Bottom, FallbackGlyph(info))
                {
                    Background = OpaqueBarBrush(),
                };
                try
                {
                    clone.ShowAt(dipRect.Left, dipRect.Top);
                    await Task.Delay(90);
                    if (!IsVisible)
                    {
                        _traySignature = "\0not-built";
                        return;
                    }

                    int xPx = (int)Math.Round(dipRect.Left * scale);
                    int yPx = (int)Math.Round(dipRect.Top * scale);
                    int wPx = Math.Max(1, (int)Math.Round(dipRect.Width * scale));
                    int hPx = Math.Max(1, (int)Math.Round(dipRect.Height * scale));
                    var shot = TrayIconCapture.CaptureScreenRect(xPx, yPx, wPx, hPx);
                    var squared = shot is not null ? TrayIconCapture.CenterSquare(shot) : null;
                    if (squared is not null)
                    {
                        FileLog.Write("taskbar", $"Icône tray capturée : {key}");
                        _trayIconCache[key] = squared;
                        if (button.Parent == _trayPanel)
                        {
                            button.Content = new Image { Source = squared, Width = 24, Height = 24, Stretch = Stretch.Uniform };
                        }
                    }
                }
                finally
                {
                    clone.Dispose();
                }
            }
        }
        catch (Exception ex)
        {
            FileLog.Write("taskbar", $"Capture des icônes tray échouée : {ex.Message}");
        }
    }

    private Brush OpaqueBarBrush()
    {
        Color color;
        try { color = (Color)ColorConverter.ConvertFromString(_settings.ColorHex); }
        catch { color = Color.FromRgb(0x23, 0x27, 0x33); }
        return Freeze(new SolidColorBrush(Color.FromArgb(255, color.R, color.G, color.B)));
    }

    internal static TrayKind ClassifyTrayButton(TrayButtonInfo button)
    {
        string name = StripDiacritics(button.Name ?? "").ToLowerInvariant();
        string cls = button.ClassName ?? "";

        // Bouton synthétique registre-only (chevron de repli) : toujours classé
        // Hidden pour que le clic ouvre le flyout des icônes cachées.
        if (button.IsRegistryOnly &&
            (name.Contains("cach") || name.Contains("hidden") || name.Contains("afficher") || name.Contains("show")))
            return TrayKind.Hidden;

        // Icône synthétique Quick Settings : cercle qui ouvre le panneau
        // Quick Settings de Windows 11 (Win+A) depuis la zone de notification custom.
        if (cls.Contains("QuickSettings") ||
            (name.Contains("quick") || name.Contains("settings") || name.Contains("actioncenter")))
            return TrayKind.QuickSettings;

        // Chevron « afficher les icônes cachées » (FR: « Afficher les icônes
        // cachées », EN: « Show hidden icons ») : StripDiacritics transforme
        // « cachées » en « cachees » -> « cacher » ne matche pas, utiliser « cach ».
        if (name.Contains("cach") || name.Contains("hidden") ||
            (cls.Contains("NormalButton") && (name.Contains("afficher") || name.Contains("show"))))
            return TrayKind.Hidden;
        if (name.Contains("volume") || name.Contains("haut-parleur") || name.Contains("speaker") ||
            name.Contains("audio") || cls.Contains("OmniButtonCenter"))
            return TrayKind.Volume;
        if (name.Contains("batter") || name.Contains("puissance") || name.Contains("battery"))
            return TrayKind.Battery;
        if (name.Contains("reseau") || name.Contains("network") || name.Contains("wi-fi") ||
            name.Contains("wifi") || name.Contains("ethernet") || name.Contains("acces internet"))
            return TrayKind.Network;
        return TrayKind.Other;
    }

    private static string StripDiacritics(string value)
    {
        var normalized = value.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(normalized.Length);
        foreach (char c in normalized)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                builder.Append(c);
        }
        return builder.ToString();
    }

    /// <summary>Nom normalisé pour comparaison : diacritiques retirés, minuscule, caractères spéciaux supprimés.</summary>
    private static string NormalizeTrayName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        var n = StripDiacritics(value).ToLowerInvariant();
        foreach (var c in "®™© .-_&()[]',\"")
            n = n.Replace(c.ToString(), "");
        return n;
    }

    /// <summary>Tente de résoudre le chemin exe d'un bouton UIA par rapprochement flou
    /// avec les entrées registre (nom d'affichage ou nom de fichier exe, contenance normalisée).
    /// Utile quand le nom UIA diffère du nom registre (ex. "copilotapp" vs " Copilot").</summary>
    private static string? ResolveExePathFuzzy(string? iconName, IReadOnlyList<TrayButtonInfo> registry)
    {
        if (string.IsNullOrWhiteSpace(iconName) || registry is null || registry.Count == 0)
            return null;

        var name = NormalizeTrayName(iconName);
        if (name.Length == 0) return null;

        foreach (var reg in registry)
        {
            if (string.IsNullOrWhiteSpace(reg.ExecutablePath)) continue;

            // Match par nom d'affichage (contenance normalisée)
            if (!string.IsNullOrWhiteSpace(reg.Name))
            {
                var regName = NormalizeTrayName(reg.Name);
                if (regName.Length > 0 && (name.Contains(regName) || regName.Contains(name)))
                    return reg.ExecutablePath;
            }

            // Match par nom de fichier exe (contenance normalisée)
            try
            {
                var exeName = NormalizeTrayName(System.IO.Path.GetFileNameWithoutExtension(reg.ExecutablePath.Trim()));
                if (exeName.Length > 0 && (name.Contains(exeName) || exeName.Contains(name)))
                    return reg.ExecutablePath;
            }
            catch { }
        }
        return null;
    }

    private static ImageSource? DecodeIconSnapshot(byte[]? snapshot)
    {
        if (snapshot is not { Length: > 0 }) return null;
        try
        {
            using var ms = new MemoryStream(snapshot);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = ms;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch { return null; }
    }

    /// <summary>
    /// Icône batterie dessinée : corps + connecteur, jauge de niveau remplie
    /// (rouge <20 %, jaune <45 %, vert au-delà), feuille blanche quand branché.
    /// Fond transparent.
    /// </summary>
    private static string F(double v) => v.ToString(CultureInfo.InvariantCulture);

    /// <summary>Geometry de rectangle arrondi en repère local (0,0 → w,h).</summary>
    private static Geometry RoundedRectLocal(double w, double h, double r)
    {
        r = Math.Max(0, Math.Min(r, Math.Min(w, h) / 2));
        if (r <= 0.01) return new RectangleGeometry(new Rect(0, 0, w, h));
        return Geometry.Parse(
            $"M {F(r)} 0 " +
            $"L {F(w - r)} 0 " +
            $"A {F(r)} {F(r)} 0 0 1 {F(w)} {F(r)} " +
            $"L {F(w)} {F(h - r)} " +
            $"A {F(r)} {F(r)} 0 0 1 {F(w - r)} {F(h)} " +
            $"L {F(r)} {F(h)} " +
            $"A {F(r)} {F(r)} 0 0 1 0 {F(h - r)} " +
            $"L 0 {F(r)} " +
            $"A {F(r)} {F(r)} 0 0 1 {F(r)} 0 Z");
    }

    /// <summary>Crée un Path arrondi positionné dans un Canvas via Canvas.Left/Top.</summary>
    private static System.Windows.Shapes.Path RoundedPath(Canvas canvas, double x, double y, double w, double h, double r,
        Brush fill, Brush stroke, double strokeThickness)
    {
        var path = new System.Windows.Shapes.Path
        {
            Data = RoundedRectLocal(w, h, r),
            Width = w,
            Height = h,
            Fill = fill,
            Stroke = stroke,
            StrokeThickness = strokeThickness,
            Stretch = Stretch.None,
        };
        Canvas.SetLeft(path, x);
        Canvas.SetTop(path, y);
        canvas.Children.Add(path);
        return path;
    }

    /// <summary>
    /// Icône batterie vectorielle adaptée à la taille du bouton tray : le glyphe
    /// (carré) est centré dans un Canvas de la taille exacte du bouton, donc jamais
    /// rogné par le bouton ou par la zone de notification.
    /// </summary>
    internal static UIElement BuildBatteryIcon(BatterySnapshot? battery, double width, double height)
    {
        var root = new Canvas
        {
            Width = width,
            Height = height,
            IsHitTestVisible = false,
        };

        double size = Math.Max(1, Math.Min(width, height));
        double offsetX = (width - size) / 2;
        double offsetY = (height - size) / 2;
        var box = new Canvas
        {
            Width = size,
            Height = size,
            IsHitTestVisible = false,
        };

        RenderBatteryGlyph(box, battery, size);

        Canvas.SetLeft(box, offsetX);
        Canvas.SetTop(box, offsetY);
        root.Children.Add(box);
        return root;
    }

    private static void RenderBatteryGlyph(Canvas root, BatterySnapshot? battery, double size)
    {
        bool hasBattery = battery is { HasBattery: true };
        int percent = battery is { HasBattery: true } ? battery.Percent : 0;
        bool charging = battery is { HasBattery: true, IsCharging: true };

        double bodyW = size * 0.7;
        double bodyH = size * 0.52;
        double bodyLeft = (size - bodyW) / 2;
        double bodyTop = (size - bodyH) / 2;
        double r = bodyH * 0.3;

        var strokeWhite = new SolidColorBrush(Color.FromArgb(235, 255, 255, 255));
        var bodyColor = hasBattery ? Color.FromRgb(198, 204, 216) : Color.FromRgb(90, 95, 105);

        // Corps (contour + remplissage sombre)
        RoundedPath(root, bodyLeft, bodyTop, bodyW, bodyH, r,
            new SolidColorBrush(Color.FromArgb(120, 0, 0, 0)), strokeWhite, 1.4);

        // Connecteur en haut à droite
        double connectorW = size * 0.07;
        double connectorH = bodyH * 0.28;
        double connectorX = bodyLeft + bodyW - r - connectorW + 1;
        double connectorY = bodyTop + (bodyH - connectorH) / 2;
        RoundedPath(root, connectorX, connectorY, connectorW, connectorH,
            Math.Min(connectorW, connectorH) / 2, new SolidColorBrush(bodyColor),
            new SolidColorBrush(Color.FromArgb(0, 0, 0, 0)), 0);

        // Jauge de niveau remplie à l'intérieur
        if (hasBattery && percent > 0)
        {
            double pad = 3;
            double fillX = bodyLeft + pad;
            double fillY = bodyTop + pad;
            double fillW = bodyW - pad * 2;
            double fillH = bodyH - pad * 2;
            double fillRatio = Math.Clamp(percent / 100.0, 0.02, 1);
            Color color = percent <= 20 ? Color.FromRgb(240, 82, 84)
                : percent <= 45 ? Color.FromRgb(240, 190, 70)
                : Color.FromRgb(86, 205, 132);
            double fillActualW = Math.Max(2, fillW * fillRatio);
            RoundedPath(root, fillX, fillY, fillActualW, fillH, Math.Min(r, fillH / 2),
                new SolidColorBrush(color),
                new SolidColorBrush(Color.FromArgb(0, 0, 0, 0)), 0);
        }

        if (charging)
        {
            // Flash de charge (petit triangle) en haut à droite, bien à l'intérieur
            double fs = Math.Max(5, size * 0.12);
            var flash = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse($"M 0 0 L {F(fs)} 0 L {F(fs / 2)} {F(fs)} Z"),
                Width = fs,
                Height = fs,
                Fill = new SolidColorBrush(Color.FromArgb(240, 255, 255, 255)),
                Stretch = Stretch.None,
            };
            Canvas.SetLeft(flash, size - fs - 4);
            Canvas.SetTop(flash, 3);
            root.Children.Add(flash);
        }
    }

    internal static string FallbackGlyph(TrayButtonInfo button)
    {
        string cls = button.ClassName;
        string name = button.Name ?? "";
        string nameLower = name.ToLowerInvariant();
        if ((cls.Contains("NormalButton")
            || (button.IsRegistryOnly && button.SourceHandle == IntPtr.Zero))
            && (nameLower.Contains("cach") || nameLower.Contains("hidden") || nameLower.Contains("afficher") || nameLower.Contains("show")))
        {
            return "⌃";
        }
        if (nameLower.Contains("volume") || nameLower.Contains("haut-parleur") || nameLower.Contains("speaker") || nameLower.Contains("audio") || cls.Contains("OmniButtonCenter")) return "🔊";
        if (nameLower.Contains("batter") || nameLower.Contains("puissance")) return "🔋";
        if (nameLower.Contains("reseau") || nameLower.Contains("network") || nameLower.Contains("wi-fi") || nameLower.Contains("wifi") || nameLower.Contains("ethernet") || cls.Contains("AccentButton")) return "📶";
        // Icône synthétique Quick Settings : cercle.
        if (cls.Contains("QuickSettings") || nameLower.Contains("quick") || nameLower.Contains("settings") || nameLower.Contains("actioncenter")) return "⚪";
        return name.Length > 0 ? name[..1] : "?";
    }

    private void OnTrayButtonLeft(TrayButtonInfo button, TrayKind kind, Button anchor)
    {
        HidePreviews();
        if (IsDeskSphereTrayIcon(button))
        {
            CloseTrayFlyout();
            FileLog.Write("taskbar", $"Clic direct sur l'icône DeskSphere du tray custom (source={button.ClassName}, nom={button.Name})");
            StartRequested?.Invoke();
            return;
        }

        // Icône de débordement hydratée (pop-up fermé) : réouvrir le pop-up et
        // cliquer à sa position réelle pour lancer l'application associée.
        if (button.IsOverflow && false)
        {
            _ = ReopenAndClickHydratedAsync(button);
            return;
        }

        string key = $"{kind}:{button.ClassName}:{button.Name}";

        if (kind == TrayKind.QuickSettings)
        {
            OpenQuickSettings();
            return;
        }

        if (_trayFlyout is not null && _trayFlyout.IsOpenFor(key))
        {
            CloseTrayFlyout();
            return;
        }

        switch (kind)
        {
            case TrayKind.Volume:
                ShowVolumeFlyout(key, anchor);
                break;
            case TrayKind.Battery:
                ShowBatteryFlyout(key, anchor);
                break;
            case TrayKind.Network:
                ShowNetworkFlyout(key, anchor);
                break;
            case TrayKind.Hidden:
                OpenHiddenIcons(button);
                break;
            default:
                if (button.IsRegistryOnly)
                {
                    if (!string.IsNullOrWhiteSpace(button.ExecutablePath))
                    {
                        ActivateTrayApplication(button.ExecutablePath);
                        break;
                    }
                    bool invoked = false;
                    try { invoked = NativeTrayService.InvokeByName(button.Name, _monitorPx); }
                    catch { }
                    if (!invoked) SyntheticTrayClick(button, rightButton: false);
                }
                else
                {
                    bool invoked = false;
                    if (!_nativeHidden)
                    {
                        try { invoked = NativeTrayService.Invoke(button, _monitorPx); }
                        catch { }
                    }
                    if (!invoked) SyntheticTrayClick(button, rightButton: false);
                }
                break;
        }
    }

    private void OpenQuickSettings()
    {
        try
        {
            CloseTrayFlyout();
            if (SystemInput.ToggleQuickSettings())
                FileLog.Write("taskbar", "QS : raccourci Win+A envoyé");
        }
        catch (Exception ex) { FileLog.Write("taskbar", $"Toggle Quick Settings échoué : {ex.Message}"); }
    }

    private TrayFlyoutWindow Flyout => _trayFlyout ??= new TrayFlyoutWindow();

    private void CloseTrayFlyout() => _trayFlyout?.HideFlyout();

    private Rect GetElementScreenDipRect(UIElement element)
    {
        Point point = element.PointToScreen(new Point(0, 0));
        double scale = GetScreenScale();
        var framework = element as FrameworkElement;
        double width = framework?.ActualWidth ?? element.RenderSize.Width;
        double height = framework?.ActualHeight ?? element.RenderSize.Height;
        return new Rect(point.X / scale, point.Y / scale, width, height);
    }

    private Rect GetMonitorDipRect()
    {
        double scale = GetScreenScale();
        return new Rect(_monitorPx.Left / scale, _monitorPx.Top / scale, _monitorPx.Width / scale, _monitorPx.Height / scale);
    }

    private void ShowFlyout(string key, UIElement content, double widthDip, UIElement anchor)
    {
        Rect iconRect;
        try { iconRect = GetElementScreenDipRect(anchor); }
        catch { return; }
        Flyout.ShowAnchored(key, content, widthDip, iconRect, _settings.Position, GetMonitorDipRect());
    }

    private static UIElement FlyoutHeader(string symbol, string text) => new Grid
    {
        Margin = new Thickness(0, 0, 0, 14),
        Children =
        {
            new Border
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
            },
            new StackPanel
            {
                Margin = new Thickness(50, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new TextBlock
                    {
                        Text = text,
                        FontSize = 15,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = Brushes.White,
                    },
                    new TextBlock
                    {
                        Text = "DeskSphere",
                        FontSize = 10.5,
                        Foreground = FlyoutMutedBrush,
                        Margin = new Thickness(0, 2, 0, 0),
                    },
                },
            },
        },
    };

    private static TextBlock FlyoutLine(string text, double fontSize = 12, bool muted = false) => new()
    {
        Text = text,
        FontSize = fontSize,
        Foreground = muted ? FlyoutMutedBrush : Brushes.White,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 0, 0, 6),
    };

    private static UIElement FlyoutDivider() => new Border
    {
        Height = 1,
        Background = new SolidColorBrush(Color.FromArgb(30, 255, 255, 255)),
        Margin = new Thickness(0, 8, 0, 10),
    };

    private static UIElement FlyoutStatus(string text, bool active, string? detail = null)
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
                Foreground = FlyoutMutedBrush,
                FontSize = 10.5,
                Margin = new Thickness(0, 2, 0, 0),
            });

        var content = new StackPanel { Orientation = Orientation.Horizontal };
        content.Children.Add(new Ellipse
        {
            Width = 8,
            Height = 8,
            Fill = active ? FlyoutAccentBrush : new SolidColorBrush(Color.FromRgb(0xFF, 0x78, 0x78)),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 9, 0),
        });
        content.Children.Add(labels);
        return new Border
        {
            CornerRadius = new CornerRadius(10),
            Background = new SolidColorBrush(Color.FromArgb(24, active ? (byte)127 : (byte)255, active ? (byte)219 : (byte)120, active ? (byte)164 : (byte)120)),
            Padding = new Thickness(11, 9, 11, 9),
            Margin = new Thickness(0, 0, 0, 8),
            Child = content,
        };
    }

    private static Button FlyoutButton(string text, Action onClick)
    {
        var button = new Button
        {
            Content = text,
            Background = FlyoutButtonBrush,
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
        return button;
    }

    private static void OpenSystemUri(string uri)
    {
        try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); }
        catch (Exception ex) { FileLog.Write("taskbar", $"Ouverture de {uri} échouée : {ex.Message}"); }
    }

    private void ActivateTrayApplication(string exePath)
    {
        try
        {
            string? ownPath = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName;
            if (!string.IsNullOrWhiteSpace(ownPath) &&
                string.Equals(RunningWindowTracker.NormalizePath(ownPath),
                    RunningWindowTracker.NormalizePath(exePath), StringComparison.OrdinalIgnoreCase))
            {
                // MainWindow est cachée avec ShowInTaskbar=false : Windows ne renseigne
                // alors généralement aucun MainWindowHandle exploitable pour l'activation.
                FileLog.Write("taskbar", "Clic sur l'icône tray DeskSphere : demande de restauration de la fenêtre principale");
                StartRequested?.Invoke();
                return;
            }
        }
        catch (Exception ex)
        {
            FileLog.Write("taskbar", $"Identification de l'application tray échouée : {ex.Message}");
        }

        ActivateExecutablePath(exePath);
    }

    internal static bool IsDeskSphereTrayIcon(TrayButtonInfo button)
    {
        if (!string.IsNullOrWhiteSpace(button.ExecutablePath))
        {
            string? ownPath = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(ownPath) &&
                string.Equals(RunningWindowTracker.NormalizePath(ownPath),
                    RunningWindowTracker.NormalizePath(button.ExecutablePath), StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return button.ClassName.StartsWith("SystemTray.", StringComparison.OrdinalIgnoreCase) &&
               string.Equals(button.Name.Trim(), "DeskSphere", StringComparison.OrdinalIgnoreCase);
    }

    private static bool ActivateExecutablePath(string exePath)
    {
        try
        {
            string full;
            try { full = System.IO.Path.GetFullPath(exePath.Trim()); }
            catch { full = exePath.Trim(); }

            if (!File.Exists(full))
            {
                FileLog.Write("taskbar", $"Activation : exe introuvable sur disque ({full})");
                return false;
            }

            var processes = Process.GetProcesses();
            try
            {
                foreach (var proc in processes)
                {
                    string? procExe;
                    try { procExe = proc.MainModule?.FileName; }
                    catch { procExe = null; }
                    if (procExe is null) continue;
                    if (!string.Equals(RunningWindowTracker.NormalizePath(procExe),
                                       RunningWindowTracker.NormalizePath(full),
                                       StringComparison.OrdinalIgnoreCase))
                        continue;

                    IntPtr hwnd = RunningWindowTracker.FindWindowForProcess(proc.Id);
                    if (hwnd == IntPtr.Zero) continue;
                    RunningWindowTracker.Activate(hwnd);
                    FileLog.Write("taskbar", $"Activation {System.IO.Path.GetFileName(full)} : fenêtre {hwnd} (PID {proc.Id})");
                    return true;
                }
            }
            finally
            {
                foreach (var proc in processes) proc.Dispose();
            }

            // Repli : nom de fichier (chemins variés / processus protégés).
            string fileName = System.IO.Path.GetFileNameWithoutExtension(full);
            foreach (var proc in Process.GetProcessesByName(fileName))
            {
                try
                {
                    IntPtr hwnd = RunningWindowTracker.FindWindowForProcess(proc.Id);
                    if (hwnd == IntPtr.Zero) continue;
                    RunningWindowTracker.Activate(hwnd);
                    FileLog.Write("taskbar", $"Activation {System.IO.Path.GetFileName(full)} : fenêtre {hwnd} (PID {proc.Id}, repli nom)");
                    return true;
                }
                catch { }
            }

            // Aucune fenêtre : lancer l'exe (les apps mono-instance recentrent
            // leur instance existante plutôt que d'en créer une seconde).
            try
            {
                Process.Start(new ProcessStartInfo(full) { UseShellExecute = true });
                FileLog.Write("taskbar", $"Activation {System.IO.Path.GetFileName(full)} : lancement (aucune fenêtre trouvée)");
                return true;
            }
            catch (Exception ex)
            {
                FileLog.Write("taskbar", $"Activation {System.IO.Path.GetFileName(full)} : lancement impossible ({ex.Message})");
                return false;
            }
        }
        catch (Exception ex)
        {
            FileLog.Write("taskbar", $"Activation application par exe échouée : {ex.Message}");
            return false;
        }
    }

    private void ShowVolumeFlyout(string key, UIElement anchor)
    {
        var flyout = new TrayFlyoutControl();
        flyout.AddHeader("son", Loc.Get("Taskbar_Volume"));

        var state = AudioEndpointService.GetState();
        FileLog.Write("taskbar", $"Flyout volume : état audio={(state is null ? "indisponible" : $"{state.DeviceName} {state.Scalar:0.00} muet={state.Muted}")}");
        if (state is null)
        {
            flyout.AddLine(Loc.Get("Taskbar_NoAudioDevice"), muted: true);
            flyout.AddButton(Loc.Get("Taskbar_OpenSoundSettings"), () =>
            {
                CloseTrayFlyout();
                OpenSystemUri("ms-settings:sound");
            });
            ShowFlyout(key, flyout, 300, anchor);
            return;
        }

        if (!string.IsNullOrWhiteSpace(state.DeviceName))
            flyout.AddLine(state.DeviceName, fontSize: 11.5, muted: true);

        var percent = new TextBlock
        {
            FontSize = 20,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brushes.White,
            Margin = new Thickness(0, 4, 0, 0),
        };

        var slider = new Slider
        {
            Minimum = 0,
            Maximum = 100,
            Width = 240,
            Height = 30,
            Foreground = FlyoutAccentBrush,
            Margin = new Thickness(0, 8, 0, 2),
            IsSnapToTickEnabled = false,
            IsMoveToPointEnabled = true,
            AutoToolTipPlacement = System.Windows.Controls.Primitives.AutoToolTipPlacement.TopLeft,
            AutoToolTipPrecision = 0,
        };
        slider.Value = state.Scalar * 100;
        percent.Text = $"{Math.Round(slider.Value)} %";
        percent.HorizontalAlignment = HorizontalAlignment.Right;
        percent.MinWidth = 52;
        percent.TextAlignment = TextAlignment.Right;

        var muteButton = new Button
        {
            Content = state.Muted ? "🔇" : "🔊",
            FontSize = 16,
            Width = 34,
            Height = 34,
            Background = FlyoutButtonBrush,
            BorderThickness = new Thickness(0),
            Focusable = false,
            Margin = new Thickness(0, 0, 10, 0),
        };
        muteButton.Click += (_, _) =>
        {
            var current = AudioEndpointService.GetState();
            bool next = !(current?.Muted ?? false);
            if (AudioEndpointService.SetMuted(next))
            {
                muteButton.Content = next ? "🔇" : "🔊";
                muteButton.ToolTip = next ? "Activer le son" : "Couper le son";
            }
        };
        muteButton.ToolTip = state.Muted ? "Activer le son" : "Couper le son";

        slider.ValueChanged += (_, _) =>
        {
            float value = (float)(slider.Value / 100.0);
            percent.Text = $"{Math.Round(slider.Value)} %";
            AudioEndpointService.SetVolume(value);
        };

        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(muteButton);
        row.Children.Add(percent);
        flyout.AddControl(slider);
        flyout.AddControl(row);

        ShowFlyout(key, flyout, 300, anchor);
    }

    private void ShowBatteryFlyout(string key, UIElement anchor)
    {
        var flyout = new TrayFlyoutControl();
        flyout.AddHeader("batterie", Loc.Get("Taskbar_Battery"));

        var battery = SystemStatusService.GetBattery();
        if (battery is null || !battery.HasBattery)
        {
            flyout.AddLine(Loc.Get("Taskbar_NoBattery"), muted: true);
        }
        else
        {
            if (battery.Percent >= 0)
            {
                flyout.AddControl(new TextBlock
                {
                    Text = $"{battery.Percent} %",
                    FontSize = 26,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = Brushes.White,
                    Margin = new Thickness(0, 0, 0, 2),
                });

                var track = new Border
                {
                    Width = 220,
                    Height = 8,
                    CornerRadius = new CornerRadius(4),
                    Background = new SolidColorBrush(Color.FromRgb(0x3A, 0x41, 0x52)),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Margin = new Thickness(0, 2, 0, 8),
                };
                track.Child = new Border
                {
                    Width = 220 * Math.Clamp(battery.Percent, 0, 100) / 100.0,
                    CornerRadius = new CornerRadius(4),
                    Background = Freeze(new SolidColorBrush(battery.Percent <= 15
                        ? Color.FromRgb(0xFF, 0x78, 0x78)
                        : Color.FromRgb(0x7F, 0xDB, 0xA4))),
                    HorizontalAlignment = HorizontalAlignment.Left,
                };
                flyout.AddControl(track);
            }

            string status = battery.IsCharging
                ? Loc.Get("Taskbar_Charging")
                : battery.Percent >= 100
                    ? Loc.Get("Taskbar_BatteryFull")
                    : Loc.Get("Taskbar_Discharging");
            flyout.AddStatus(status, battery.IsCharging || battery.Percent > 15);

            if (!battery.IsCharging && battery.EstimatedRemaining is TimeSpan remaining)
            {
                string total = remaining.TotalHours >= 1
                    ? $"{(int)remaining.TotalHours} h {remaining.Minutes:00} min"
                    : $"{remaining.Minutes} min";
                flyout.AddLine($"≈ {total}", muted: true);
            }
        }

        flyout.AddButton(Loc.Get("Taskbar_OpenPowerSettings"), () =>
        {
            CloseTrayFlyout();
            OpenSystemUri("ms-settings:batterysaver");
        });
        ShowFlyout(key, flyout, 264, anchor);
    }

    private void ShowNetworkFlyout(string key, UIElement anchor)
    {
        var flyout = new TrayFlyoutControl();
        flyout.AddHeader("reseau", Loc.Get("Taskbar_Network"));

        var network = SystemStatusService.GetNetwork();
        flyout.AddStatus(
            network.Connected ? Loc.Get("Taskbar_Connected") : Loc.Get("Taskbar_NotConnected"),
            network.Connected,
            network.Ssid);
        if (!string.IsNullOrWhiteSpace(network.Ssid))
            flyout.AddDivider();
        foreach (string line in network.Lines)
            flyout.AddLine(line, fontSize: 11.5, muted: true);

        flyout.AddButton(Loc.Get("Taskbar_OpenNetworkSettings"), () =>
        {
            CloseTrayFlyout();
            OpenSystemUri("ms-settings:network");
        });
        ShowFlyout(key, flyout, 300, anchor);
    }

    private void OpenHiddenIcons(TrayButtonInfo button)
    {
        HidePreviews();
        OpenNativeHiddenIcons(button);
    }

    /// <summary>
    /// Clic synthétique pour les boutons tray natifs (menus contextuels, repli).
    /// Barre native visible : barre DeskSphere masquée le temps du clic curseur
    /// réel aux coordonnées natives, sinon c'est elle qui le recevrait.
    /// Barre native cachée par nous (cloquée, hors écran) : le clic curseur
    /// frapperait le bureau — messages postés directement à la fenêtre tray
    /// aux coordonnées client d'origine (SourceRectRelative), qu'elle traite
    /// même cloquée.
    /// Icônes registre-only : pas de rect physique — on tente de retrouver le
    /// bouton via UIA (nom), puis on active le processus associé si possible.
    /// </summary>
    private void SyntheticTrayClick(TrayButtonInfo button, bool rightButton)
    {
        HidePreviews();
        CloseTrayFlyout();

        // Icône registre-only : pas de rect physique ni de handle source.
        // Retenter l'UIA par nom pour obtenir un rect, puis cliquer.
        if (button.IsRegistryOnly)
        {
            var fresh = NativeTrayService.GetButtons(_monitorPx);
            var match = fresh.FirstOrDefault(b =>
                string.Equals(b.Name, button.Name, StringComparison.OrdinalIgnoreCase));
            if (match is not null && !match.IsRegistryOnly)
            {
                // Retrouvé via UIA : cliquer normalement.
                SyntheticTrayClick(match with { }, rightButton);
                return;
            }
            // Toujours introuvable : ne pas réactiver la barre native (InvokeClock/
            // chevron réouvrirait TopLevelWindowForOverflowXamlIsland). Activer
            // le processus associé si un chemin exe est disponible.
            if (!string.IsNullOrWhiteSpace(button.ExecutablePath))
            {
                ActivateTrayApplication(button.ExecutablePath);
                return;
            }
            FileLog.Write("taskbar", $"Clic tray registre-only non résolu : {button.Name}");
            return;
        }

        if (_nativeHidden)
        {
            var rel = button.SourceRectRelative;
            int cx = (rel.Left + rel.Right) / 2;
            int cy = (rel.Top + rel.Bottom) / 2;
            IntPtr trayHwnd = button.SourceHandle;
            if (trayHwnd != IntPtr.Zero)
            {
                uint down = rightButton ? WmRbuttonDown : WmLbuttonDown;
                uint up = rightButton ? WmRbuttonUp : WmLbuttonUp;
                IntPtr mk = (IntPtr)(rightButton ? MkRbutton : MkLbutton);
                IntPtr lParam = (IntPtr)((cy << 16) | (cx & 0xFFFF));
                PostMessage(trayHwnd, down, mk, lParam);
                System.Threading.Thread.Sleep(40);
                PostMessage(trayHwnd, up, IntPtr.Zero, lParam);
                FileLog.Write("taskbar", $"Clic tray synthétique (native cachée) {(rightButton ? "droit" : "gauche")} client=({cx},{cy}) : {button.ClassName}");
            }
            else
            {
                FileLog.Write("taskbar", $"Clic tray synthétique (native cachée) impossible : source={button.SourceHandle}");
            }
            return;
        }

        _restoreAfterSyntheticClick = IsVisible;
        try { Hide(); } catch { /* déjà masquée */ }

        int centerX = (button.PhysicalRect.Left + button.PhysicalRect.Right) / 2;
        int centerY = (button.PhysicalRect.Top + button.PhysicalRect.Bottom) / 2;
        try { SystemInput.ClickAt(centerX, centerY, rightButton); }
        catch (Exception ex) { FileLog.Write("taskbar", $"Clic tray synthétique échoué : {ex.Message}"); }

        _syntheticRestoreTimer.Stop();
        _syntheticRestoreTimer.Start();
    }

    // Messages souris postés à la fenêtre tray quand la barre native est cachée.
    private const uint WmLbuttonDown = 0x0201;
    private const uint WmLbuttonUp = 0x0202;
    private const uint WmRbuttonDown = 0x0204;
    private const uint WmRbuttonUp = 0x0205;
    private const int MkLbutton = 0x0001;
    private const int MkRbutton = 0x0002;

    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    private void UpdateClock()
    {
        if (_clock is null) return;
        var now = DateTime.Now;
        bool horizontal = TaskbarGeometry.IsHorizontal(_settings.Position);
        // L'horloge suit l'épaisseur choisie (56 DIP → 11,5 historique).
        var text = new[]
        {
            _settings.ShowTime ? now.ToString("HH:mm") : "",
            _settings.ShowDate ? (horizontal ? now.ToString("d") : now.ToString("dd/MM")) : "",
        }.Where(s => s.Length > 0);

        if (horizontal)
        {
            _clock.FontSize = Math.Clamp(_settings.EffectiveHeightDip * 0.205, 10, 22);
            _clock.Text = string.Join("\n", text);
        }
        else
        {
            _clock.FontSize = Math.Clamp(_settings.EffectiveHeightDip * 0.19, 9.5, 20);
            _clock.Text = string.Join("\n", text);
        }
        _clock.ToolTip = now.ToString("dddd dd MMMM yyyy");
        // La largeur du texte peut varier (date) : les segments multi-docks se remesurent.
        ScheduleShapeRedraw();
    }

    // ---------- Fond canvas : parallélépipède et multi-docks ----------

    /// <summary>Redessine le fond canvas au prochain passage de layout (positions mesurables).</summary>
    private void ScheduleShapeRedraw()
    {
        if (!TaskbarGeometry.UsesCanvasBackground(_settings.Shape)) return;
        if (_shapeDrawQueued) return;
        _shapeDrawQueued = true;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            _shapeDrawQueued = false;
            try { DrawShapeBackground(); } catch { /* fond seulement : ne jamais bloquer la barre */ }
        }), DispatcherPriority.Loaded);
    }

    private void DrawShapeBackground()
    {
        BackgroundCanvas.Children.Clear();
        if (!TaskbarGeometry.UsesCanvasBackground(_settings.Shape)) return;
        double w = BackgroundCanvas.ActualWidth;
        double h = BackgroundCanvas.ActualHeight;
        if (w <= 0 || h <= 0) return;

        var (baseBrush, lightBrush, darkBrush) = ShadeBrushes(_settings);
        if (_settings.Shape == TaskbarShape.Parallelepiped)
            DrawParallelepiped(w, h, baseBrush, lightBrush, darkBrush);
        else
            DrawSegmentDocks(w, h, baseBrush);
    }

    /// <summary>Teintes dérivées de la couleur réglée : base, dessus éclairé, dessous assombri (même opacité).</summary>
    private static (Brush Base, Brush Light, Brush Dark) ShadeBrushes(TaskbarSettings settings)
    {
        Color color;
        try { color = (Color)ColorConverter.ConvertFromString(settings.ColorHex); }
        catch { color = Color.FromRgb(0x23, 0x27, 0x33); }
        int alpha = Math.Clamp(settings.OpacityPercent, 0, 100) * 255 / 100;
        Color Mix(Color c, double towardWhite) => Color.FromArgb(
            (byte)alpha,
            (byte)Math.Round(c.R + ((255 - c.R) * towardWhite)),
            (byte)Math.Round(c.G + ((255 - c.G) * towardWhite)),
            (byte)Math.Round(c.B + ((255 - c.B) * towardWhite)));
        Color Darken(Color c, double factor) => Color.FromArgb(
            (byte)alpha,
            (byte)Math.Round(c.R * factor),
            (byte)Math.Round(c.G * factor),
            (byte)Math.Round(c.B * factor));
        return (
            Freeze(new SolidColorBrush(Color.FromArgb((byte)alpha, color.R, color.G, color.B))),
            Freeze(new SolidColorBrush(Mix(color, 0.28))),
            Freeze(new SolidColorBrush(Darken(color, 0.62))));
    }

    /// <summary>
    /// Dalle en parallélépipède : silhouette chanfreinée aux deux extrémités,
    /// bande supérieure éclairée (face du dessus), bande inférieure assombrie.
    /// Coordonnées normalisées (u le long de la barre, v dans l'épaisseur,
    /// v=0 côté intérieur de l'écran) converties selon la position.
    /// </summary>
    private void DrawParallelepiped(double w, double h, Brush baseBrush, Brush lightBrush, Brush darkBrush)
    {
        bool horizontal = TaskbarGeometry.IsHorizontal(_settings.Position);
        double length = horizontal ? w : h;
        double thick = horizontal ? h : w;
        double chamfer = Math.Clamp(length * 0.012, 8, 26);
        double band = Math.Clamp(thick * 0.2, 5, 16);

        Point Map(double uPx, double vPx)
        {
            // uPx : distance depuis le début le long de la barre ; vPx : 0 = bord intérieur (clair).
            if (horizontal)
            {
                double y = _settings.Position == TaskbarPosition.Bottom ? vPx : thick - vPx;
                return new Point(uPx, y);
            }
            double x = _settings.Position == TaskbarPosition.Left ? thick - vPx : vPx;
            return new Point(x, uPx);
        }

        void Band(double v0, double v1, bool chamferTop, bool chamferBottom, Brush fill)
        {
            var points = new PointCollection
            {
                Map(chamferTop ? chamfer : 0, v0),
                Map(length - (chamferTop ? chamfer : 0), v0),
                Map(length - (chamferBottom ? chamfer : 0), v1),
                Map(chamferBottom ? chamfer : 0, v1),
            };
            BackgroundCanvas.Children.Add(new Polygon { Points = points, Fill = fill, StrokeThickness = 0 });
        }

        Band(0, band, chamferTop: true, chamferBottom: false, lightBrush);
        Band(band, thick - band, chamferTop: false, chamferBottom: false, baseBrush);
        Band(thick - band, thick, chamferTop: false, chamferBottom: true, darkBrush);
    }

    /// <summary>
    /// Panneaux multi-docks : un rectangle arrondi par segment, tous de la même
    /// longueur (division égale du contenu). L'horloge unique ferme le dernier segment.
    /// </summary>
    private void DrawSegmentDocks(double w, double h, Brush baseBrush)
    {
        int segments = TaskbarGeometry.GetSegmentCount(_settings.Shape);
        if (segments < 2) return;
        bool horizontal = TaskbarGeometry.IsHorizontal(_settings.Position);
        double length = horizontal ? w : h;
        double thick = horizontal ? h : w;
        double insetCross = 5;
        double radius = Math.Min(TaskbarGeometry.GetCornerRadiusDip(_settings.Shape, _settings.EffectiveHeightDip), Math.Max(0, (thick - (2 * insetCross)) / 2));

        // Bornes le long de l'axe : centres des espaceurs si mesurables.
        var centers = new List<double>();
        try
        {
            foreach (var spacer in _segmentSpacers)
            {
                if (!spacer.IsLoaded || spacer.ActualWidth <= 0) continue;
                Point p = spacer.TranslatePoint(new Point(0, 0), BackgroundCanvas);
                centers.Add(horizontal ? p.X + (spacer.ActualWidth / 2) : p.Y + (spacer.ActualHeight / 2));
            }
            centers.Sort();
        }
        catch { centers.Clear(); }

        double contentStart = 4;
        double contentEnd = length - 4;
        try
        {
            if (_iconsPanel is not null && _iconsPanel.IsLoaded)
            {
                Point p = _iconsPanel.TranslatePoint(new Point(0, 0), BackgroundCanvas);
                contentStart = Math.Max(4, (horizontal ? p.X : p.Y) - 6);
            }
            if (_clock is not null && _clock.IsLoaded && _clock.ActualWidth > 0)
            {
                Point p = _clock.TranslatePoint(new Point(0, 0), BackgroundCanvas);
                contentEnd = Math.Min(length - 4, (horizontal ? p.X + _clock.ActualWidth : p.Y + _clock.ActualHeight) + 6);
            }
        }
        catch { /* repli pleine longueur ci-dessous */ }

        // Tous les panneaux ont EXACTEMENT la même longueur, par construction :
        // division égale du contenu (début des icônes → fin de l'horloge). Les
        // groupes d'icônes du flux sont alignés sur ces bornes par les
        // remplisseurs (voir ComputeEqualSegmentFillers) ; en placement libre,
        // la division donne de toute façon des panneaux égaux.
        _ = centers; // mesures des espaceurs conservées pour diagnostic éventuel
        var bounds = new List<(double Start, double End)>();
        {
            double avail = Math.Max(0, contentEnd - contentStart);
            double segLen = (avail - ((segments - 1) * SegmentGapDip)) / segments;
            if (segLen >= 24)
            {
                for (int i = 0; i < segments; i++)
                {
                    double s = contentStart + (i * (segLen + SegmentGapDip));
                    bounds.Add((s, s + segLen));
                }
            }
        }

        foreach (var (start, end) in bounds)
        {
            var rect = new Rectangle
            {
                Width = horizontal ? end - start : thick - (2 * insetCross),
                Height = horizontal ? thick - (2 * insetCross) : end - start,
                RadiusX = radius,
                RadiusY = radius,
                Fill = baseBrush,
                Stroke = PanelBorderBrush,
                StrokeThickness = 1,
            };
            Canvas.SetLeft(rect, horizontal ? start : insetCross);
            Canvas.SetTop(rect, horizontal ? insetCross : start);
            BackgroundCanvas.Children.Add(rect);
        }
    }

    private static Brush MakeBackground(TaskbarSettings settings)
    {
        Color color;
        try { color = (Color)ColorConverter.ConvertFromString(settings.ColorHex); }
        catch { color = Color.FromRgb(0x23, 0x27, 0x33); }

        int alpha = Math.Clamp(settings.OpacityPercent, 0, 100) * 255 / 100;
        return Freeze(new SolidColorBrush(Color.FromArgb((byte)alpha, color.R, color.G, color.B)));
    }

    private static T Freeze<T>(T brush)
        where T : Brush
    {
        if (brush.CanFreeze) brush.Freeze();
        return brush;
    }
}
