using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using DeskSphere.Core;
using DeskSphere.Core.Taskbar;
using DeskSphere.App.Taskbar;

namespace DeskSphere.App;

/// <summary>
/// Aperçu fidèle et interactif du bureau sélectionné (fond d'écran, icônes visibles, barre des tâches).
/// </summary>
public partial class DesktopPreviewControl : UserControl
{
    public event EventHandler? WallpaperClicked;
    public event EventHandler? IconsClicked;
    public event EventHandler? TaskbarClicked;
    public event EventHandler? NotificationsClicked;

    /// <summary>Ordre final de la barre (tous les jetons, y compris système) après réordonnancement.</summary>
    public event Action<IReadOnlyList<string>>? TaskbarOrderChanged;
    /// <summary>Position absolue (axe de la barre, sécurité Y=0) après déplacement en alignment Custom.</summary>
    public event Action<string, double, double>? TaskbarPlacementChanged;

    private string? _lastWallpaperPath;
    private List<TrayButtonInfo>? _trayPreviewIcons;
    private string _trayPreviewSignature = "";
    private Func<IReadOnlyList<CustomTaskbarWindow.TrayPreviewIcon>>? _trayIconProvider;

    private bool _allowIconDrag;
    private bool _allowTaskbarDrag;
    private bool _iconDragActive;
    private bool _iconDragMoved;
    private StackPanel? _iconDragTile;
    private PreviewIconEntry? _iconDragEntry;
    private Point _iconDragStartPointer;
    private double _iconDragOffsetX;
    private double _iconDragOffsetY;
    private double _iconDragStartX;
    private double _iconDragStartY;

    private bool _taskbarDragActive;
    private bool _taskbarDragMoved;
    private bool _taskbarDragCustom;
    private bool _taskbarDragHorizontal;
    private Button? _taskbarDragButton;
    private Canvas? _taskbarDragCanvas;
    private string? _taskbarDragToken;
    private Point _taskbarDragStart;
    private List<string>? _taskbarDragStartOrder;
    private int _taskbarDragTargetIndex;
    private int _taskbarDragStartCell;
    private int _taskbarDragTargetCell;
    private double _taskbarDragStartLeft;
    private double _taskbarDragStartTop;

    // Tuile d'icône du bureau : l'icône 48 est centrée dans une tuile de 92,
    // avec une marge de 4. Le Canvas est positionné sur l'icône, pas sur la tuile.
    private const double IconTileWidth = 92;
    private const double IconTileMargin = 4;
    private const double PreviewIconSize = 48;
    private const double TileIconOffsetX = IconTileMargin + (IconTileWidth - PreviewIconSize) / 2;
    private const double TileIconOffsetY = IconTileMargin;

    public DesktopPreviewControl()
    {
        InitializeComponent();
        double sw = SystemParameters.PrimaryScreenWidth;
        double sh = SystemParameters.PrimaryScreenHeight;
        if (sw >= 640 && sh >= 480)
        {
            ScreenCanvas.Width = sw;
            ScreenCanvas.Height = sh;
        }
    }

    public bool IsIconDragging => _iconDragActive;
    public bool IsTaskbarDragging => _taskbarDragActive;

    public void Render(
        string? wallpaperPath,
        IReadOnlyList<PreviewIconEntry> visibleIcons,
        TaskbarSettings taskbarSettings,
        Func<string, ImageSource?> iconExtractor,
        Func<IReadOnlyList<CustomTaskbarWindow.TrayPreviewIcon>>? trayIconProvider = null,
        bool allowIconDrag = false,
        bool allowTaskbarDrag = false)
    {
        _trayIconProvider = trayIconProvider;
        _allowIconDrag = allowIconDrag;
        _allowTaskbarDrag = allowTaskbarDrag;
        RenderWallpaper(wallpaperPath);
        RenderIcons(visibleIcons);

        double thickness = Math.Clamp(taskbarSettings.EffectiveHeightDip, 36, 104);
        RenderTaskbar(taskbarSettings, iconExtractor, thickness);
    }

    private void RenderWallpaper(string? wallpaperPath)
    {
        string? effectivePath = !string.IsNullOrWhiteSpace(wallpaperPath) && File.Exists(wallpaperPath)
            ? wallpaperPath
            : GetCurrentWindowsWallpaperPath();

        if (string.Equals(_lastWallpaperPath, effectivePath, StringComparison.OrdinalIgnoreCase) &&
            PreviewWallpaperImage.Source is not null)
        {
            return;
        }

        _lastWallpaperPath = effectivePath;

        if (!string.IsNullOrWhiteSpace(effectivePath) && File.Exists(effectivePath))
        {
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.DecodePixelWidth = 1280;
                bmp.UriSource = new Uri(effectivePath, UriKind.Absolute);
                bmp.EndInit();
                bmp.Freeze();
                PreviewWallpaperImage.Source = bmp;
                return;
            }
            catch
            {
                // Fallback sur fond uni si image illisible.
            }
        }

        PreviewWallpaperImage.Source = null;
    }

    private static string? GetCurrentWindowsWallpaperPath()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop");
            var path = key?.GetValue("WallPaper") as string;
            return !string.IsNullOrWhiteSpace(path) && File.Exists(path) ? path : null;
        }
        catch
        {
            return null;
        }
    }

    private void RenderIcons(IReadOnlyList<PreviewIconEntry> visibleIcons)
    {
        IconsLayer.Children.Clear();

        double canvasW = ScreenCanvas.Width;
        double canvasH = ScreenCanvas.Height;
        double cellW = 104;
        double cellH = 112;
        double startX = 24;
        double startY = 24;
        double maxY = Math.Max(startY + cellH, canvasH - 110);

        double autoX = startX;
        double autoY = startY;
        double maxIconRight = 0;
        double maxIconBottom = 0;

        foreach (var entry in visibleIcons)
        {
            bool hasPosition = entry.X.HasValue && entry.Y.HasValue &&
                (entry.ExactPosition || (entry.X.Value > 1 && entry.Y.Value > 1));

            double x;
            double y;
            double tileX;
            double tileY;

            if (hasPosition)
            {
                // Position réelle de l'icône (DIP) : la tuile est décalée pour que
                // l'image 48 px tombe exactement sur cette coordonnée.
                x = entry.X!.Value;
                y = entry.Y!.Value;
                tileX = x - TileIconOffsetX;
                tileY = y - TileIconOffsetY;
            }
            else
            {
                // Icône sans position exploitable (layout partiel) : flux vertical.
                tileX = autoX;
                tileY = autoY;
                x = tileX + TileIconOffsetX;
                y = tileY + TileIconOffsetY;
                autoY += cellH;
                if (autoY + cellH > maxY)
                {
                    autoY = startY;
                    autoX += cellW;
                }
            }

            // Ne pas dessiner une icône entièrement hors de l'écran ; les icônes
            // partiellement visibles restent dessinées (le canvas clipe).
            if (x + PreviewIconSize < 0 || y + PreviewIconSize < 0 || x > canvasW || y > canvasH)
                continue;

            var tile = BuildDesktopIconTile(entry);
            if (_allowIconDrag && entry.ExactPosition && entry.X.HasValue && entry.Y.HasValue)
                AttachDesktopIconDrag(tile, entry);
            tile.MouseRightButtonUp += (_, e) =>
            {
                e.Handled = true;
                IconsClicked?.Invoke(this, EventArgs.Empty);
            };

            Canvas.SetLeft(tile, tileX);
            Canvas.SetTop(tile, tileY);
            IconsLayer.Children.Add(tile);

            maxIconRight = Math.Max(maxIconRight, x + PreviewIconSize);
            maxIconBottom = Math.Max(maxIconBottom, y + PreviewIconSize);
        }

        if (visibleIcons.Count > 0)
        {
            IconsSelectionRing.Width = Math.Min(canvasW - 36, Math.Max(140, maxIconRight - 8));
            IconsSelectionRing.Height = Math.Min(canvasH - 96, Math.Max(140, maxIconBottom - 8));
        }
        else
        {
            IconsSelectionRing.Width = 220;
            IconsSelectionRing.Height = 160;
        }
    }

    private void AttachDesktopIconDrag(StackPanel tile, PreviewIconEntry entry)
    {
        tile.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Left) return;
            if (!_allowIconDrag || !entry.ExactPosition || entry.X is null || entry.Y is null) return;

            _iconDragActive = true;
            _iconDragMoved = false;
            _iconDragTile = tile;
            _iconDragEntry = entry;
            _iconDragStartX = Canvas.GetLeft(tile);
            _iconDragStartY = Canvas.GetTop(tile);
            _iconDragStartPointer = e.GetPosition(IconsLayer);
            // Le point de la souris sur l'image 48 reste collé au curseur.
            _iconDragOffsetX = _iconDragStartPointer.X - (Canvas.GetLeft(tile) + TileIconOffsetX);
            _iconDragOffsetY = _iconDragStartPointer.Y - (Canvas.GetTop(tile) + TileIconOffsetY);

            try { tile.CaptureMouse(); } catch { /* capture déjà prise */ }
            e.Handled = true;
        };

        tile.PreviewMouseMove += (_, e) =>
        {
            if (!_iconDragActive || !ReferenceEquals(_iconDragTile, tile)) return;
            if (e.LeftButton != MouseButtonState.Pressed)
            {
                EndIconDrag(tile, cancel: true);
                return;
            }

            var p = e.GetPosition(IconsLayer);
            if (!_iconDragMoved)
            {
                if ((p - _iconDragStartPointer).Length < 4) return;
                _iconDragMoved = true;
                tile.Opacity = 0.75;
                Canvas.SetZIndex(tile, 10);
            }

            double maxX = Math.Max(0, ScreenCanvas.Width - PreviewIconSize);
            double maxY = Math.Max(0, ScreenCanvas.Height - PreviewIconSize);
            double x = Math.Clamp(p.X - _iconDragOffsetX, 0, maxX);
            double y = Math.Clamp(p.Y - _iconDragOffsetY, 0, maxY);
            Canvas.SetLeft(tile, x - TileIconOffsetX);
            Canvas.SetTop(tile, y - TileIconOffsetY);
            e.Handled = true;
        };

        tile.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (!_iconDragActive || !ReferenceEquals(_iconDragTile, tile)) return;
            EndIconDrag(tile, cancel: !_iconDragMoved);
            e.Handled = true;
        };

        tile.LostMouseCapture += (_, _) =>
        {
            if (_iconDragActive && ReferenceEquals(_iconDragTile, tile))
                EndIconDrag(tile, cancel: true);
        };
    }

    private void EndIconDrag(StackPanel tile, bool cancel)
    {
        _iconDragActive = false;
        var entry = _iconDragEntry;
        double startX = _iconDragStartX;
        double startY = _iconDragStartY;

        if (cancel || entry is null || !_iconDragMoved)
        {
            Canvas.SetLeft(tile, startX);
            Canvas.SetTop(tile, startY);
        }

        try { if (tile.IsMouseCaptured) tile.ReleaseMouseCapture(); } catch { /* déjà relâchée */ }
        tile.Opacity = 1.0;
        Canvas.SetZIndex(tile, 0);
        _iconDragTile = null;
        _iconDragEntry = null;
    }

    private void AttachTaskbarFlowDrag(Button button, string token, Panel panel, TaskbarSettings settings)
    {
        bool horizontal = TaskbarGeometry.IsHorizontal(settings.Position);

        button.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Left) return;
            if (!_allowTaskbarDrag) return;

            _taskbarDragActive = true;
            _taskbarDragMoved = false;
            _taskbarDragCustom = false;
            _taskbarDragHorizontal = horizontal;
            _taskbarDragButton = button;
            _taskbarDragCanvas = null;
            _taskbarDragToken = token;
            _taskbarDragStart = e.GetPosition(panel);
            _taskbarDragStartOrder = GetTaskbarButtonOrder(panel);
            _taskbarDragTargetIndex = IndexOfToken(_taskbarDragStartOrder, token);

            try { button.CaptureMouse(); } catch { /* capture déjà prise */ }
            e.Handled = true;
        };

        button.PreviewMouseMove += (_, e) =>
        {
            if (!_taskbarDragActive || !ReferenceEquals(_taskbarDragButton, button)) return;
            if (e.LeftButton != MouseButtonState.Pressed)
            {
                EndTaskbarDrag(button, cancel: true);
                return;
            }

            var p = e.GetPosition(panel);
            if (!_taskbarDragMoved)
            {
                if ((p - _taskbarDragStart).Length < 4) return;
                _taskbarDragMoved = true;
                button.Opacity = 0.6;
                Panel.SetZIndex(button, 10);
            }

            _taskbarDragTargetIndex = ComputeTaskbarInsertIndex(panel, button, p, horizontal);
            double delta = (horizontal ? p.X : p.Y) - (horizontal ? _taskbarDragStart.X : _taskbarDragStart.Y);
            button.RenderTransform = new TranslateTransform(horizontal ? delta : 0, horizontal ? 0 : delta);
            e.Handled = true;
        };

        button.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (!_taskbarDragActive || !ReferenceEquals(_taskbarDragButton, button)) return;

            if (_taskbarDragMoved && _taskbarDragStartOrder is not null)
            {
                var start = _taskbarDragStartOrder;
                var order = new List<string>(start);
                order.RemoveAll(t => string.Equals(t, _taskbarDragToken, StringComparison.OrdinalIgnoreCase));
                int index = Math.Clamp(_taskbarDragTargetIndex, 0, order.Count);
                order.Insert(index, _taskbarDragToken!);
                if (!order.SequenceEqual(start, StringComparer.OrdinalIgnoreCase))
                    TaskbarOrderChanged?.Invoke(order);
            }

            EndTaskbarDrag(button, cancel: !_taskbarDragMoved);
            e.Handled = true;
        };

        button.LostMouseCapture += (_, _) =>
        {
            if (_taskbarDragActive && ReferenceEquals(_taskbarDragButton, button))
                EndTaskbarDrag(button, cancel: true);
        };
    }

    private void AttachTaskbarCustomDrag(Button button, string token, Canvas canvas, double iconSize, double spacing, TaskbarSettings settings)
    {
        bool horizontal = TaskbarGeometry.IsHorizontal(settings.Position);
        double cellSize = Math.Max(1, iconSize + spacing);

        button.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Left) return;
            if (!_allowTaskbarDrag) return;

            _taskbarDragActive = true;
            _taskbarDragMoved = false;
            _taskbarDragCustom = true;
            _taskbarDragHorizontal = horizontal;
            _taskbarDragButton = button;
            _taskbarDragCanvas = canvas;
            _taskbarDragToken = token;
            _taskbarDragStart = e.GetPosition(canvas);
            _taskbarDragStartLeft = Canvas.GetLeft(button);
            _taskbarDragStartTop = Canvas.GetTop(button);
            _taskbarDragStartCell = (int)Math.Round((horizontal ? _taskbarDragStartLeft : _taskbarDragStartTop) / cellSize);
            _taskbarDragTargetCell = _taskbarDragStartCell;

            try { button.CaptureMouse(); } catch { /* capture déjà prise */ }
            e.Handled = true;
        };

        button.PreviewMouseMove += (_, e) =>
        {
            if (!_taskbarDragActive || !ReferenceEquals(_taskbarDragButton, button)) return;
            if (e.LeftButton != MouseButtonState.Pressed)
            {
                EndTaskbarDrag(button, cancel: true);
                return;
            }

            var p = e.GetPosition(canvas);
            if (!_taskbarDragMoved)
            {
                if ((p - _taskbarDragStart).Length < 4) return;
                _taskbarDragMoved = true;
                button.Opacity = 0.6;
                Panel.SetZIndex(button, 10);
            }

            double alongRaw = horizontal ? p.X : p.Y;
            int maxCells = Math.Max(1, (int)((horizontal ? canvas.Width : canvas.Height) / cellSize));
            int target = (int)Math.Round(alongRaw / cellSize);
            target = Math.Clamp(target, 0, maxCells - 1);

            bool occupied = canvas.Children.OfType<Button>().Any(child =>
                !ReferenceEquals(child, button) &&
                Math.Round((horizontal ? Canvas.GetLeft(child) : Canvas.GetTop(child)) / cellSize) == target);
            if (occupied) target = _taskbarDragStartCell;
            _taskbarDragTargetCell = target;

            double along = target * cellSize;
            double cross = Math.Max(0, (horizontal ? canvas.Height - iconSize : canvas.Width - iconSize) / 2);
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
            e.Handled = true;
        };

        button.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (!_taskbarDragActive || !ReferenceEquals(_taskbarDragButton, button)) return;

            if (_taskbarDragMoved && _taskbarDragTargetCell != _taskbarDragStartCell && _taskbarDragToken is not null)
            {
                double along = horizontal ? Canvas.GetLeft(button) : Canvas.GetTop(button);
                TaskbarPlacementChanged?.Invoke(_taskbarDragToken, along, 0);
            }

            EndTaskbarDrag(button, cancel: !_taskbarDragMoved);
            e.Handled = true;
        };

        button.LostMouseCapture += (_, _) =>
        {
            if (_taskbarDragActive && ReferenceEquals(_taskbarDragButton, button))
                EndTaskbarDrag(button, cancel: true);
        };
    }

    private static int ComputeTaskbarInsertIndex(Panel panel, Button dragged, Point p, bool horizontal)
    {
        var buttons = panel.Children.OfType<Button>().ToList();
        int insert = 0;
        bool inserted = false;
        foreach (var child in buttons)
        {
            if (ReferenceEquals(child, dragged)) continue;
            Point origin;
            try { origin = child.TranslatePoint(new Point(0, 0), panel); }
            catch { continue; }
            if (double.IsNaN(origin.X) || double.IsNaN(origin.Y)) continue;
            double center = horizontal ? origin.X + child.ActualWidth / 2 : origin.Y + child.ActualHeight / 2;
            double axis = horizontal ? p.X : p.Y;
            if (axis < center)
            {
                inserted = true;
                break;
            }
            insert++;
        }
        if (!inserted) insert = Math.Max(0, buttons.Count - 1);
        return insert;
    }

    private static List<string> GetTaskbarButtonOrder(Panel panel) =>
        panel.Children.OfType<Button>()
            .Where(b => b.Tag is string t && !string.IsNullOrWhiteSpace(t))
            .Select(b => (string)b.Tag!)
            .ToList();

    private static int IndexOfToken(IReadOnlyList<string> order, string token)
    {
        for (int i = 0; i < order.Count; i++)
        {
            if (string.Equals(order[i], token, StringComparison.OrdinalIgnoreCase))
                return i;
        }
        return -1;
    }

    private void EndTaskbarDrag(Button button, bool cancel)
    {
        _taskbarDragActive = false;
        if (cancel && _taskbarDragCustom && _taskbarDragCanvas is Canvas canvas)
        {
            Canvas.SetLeft(button, _taskbarDragStartLeft);
            Canvas.SetTop(button, _taskbarDragStartTop);
        }
        try { if (button.IsMouseCaptured) button.ReleaseMouseCapture(); } catch { /* déjà relâchée */ }
        button.Opacity = 1.0;
        button.RenderTransform = null;
        Panel.SetZIndex(button, 0);
        _taskbarDragButton = null;
        _taskbarDragToken = null;
        _taskbarDragCanvas = null;
        _taskbarDragCustom = false;
    }

    private static StackPanel BuildDesktopIconTile(PreviewIconEntry entry)
    {
        var panel = new StackPanel
        {
            Width = 92,
            Margin = new Thickness(4),
            HorizontalAlignment = HorizontalAlignment.Center,
            Cursor = Cursors.Hand,
            Background = Brushes.Transparent,
        };

        if (entry.Icon is not null)
        {
            panel.Children.Add(new Image
            {
                Source = entry.Icon,
                Width = 48,
                Height = 48,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 6),
                Stretch = Stretch.Uniform,
            });
        }
        else
        {
            panel.Children.Add(new Border
            {
                Width = 44,
                Height = 44,
                CornerRadius = new CornerRadius(8),
                Background = new SolidColorBrush(Color.FromArgb(140, 255, 255, 255)),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 2, 0, 8),
            });
        }

        panel.Children.Add(new TextBlock
        {
            Text = entry.Name,
            Foreground = Brushes.White,
            FontSize = 14,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            MaxHeight = 38,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Effect = new DropShadowEffect
            {
                Color = Colors.Black,
                BlurRadius = 4,
                ShadowDepth = 1,
                Opacity = 0.9,
            },
        });

        return panel;
    }

    private void RenderTaskbar(TaskbarSettings settings, Func<string, ImageSource?> iconExtractor, double thickness)
    {
        PreviewTaskbarInner.Children.Clear();

        if (!settings.Enabled)
        {
            // Aperçu sobre de la barre native Windows 11 en bas
            PreviewTaskbarBorder.HorizontalAlignment = HorizontalAlignment.Stretch;
            PreviewTaskbarBorder.VerticalAlignment = VerticalAlignment.Bottom;
            PreviewTaskbarBorder.Width = double.NaN;
            PreviewTaskbarBorder.Height = 48;
            PreviewTaskbarBorder.Margin = new Thickness(0);
            PreviewTaskbarBorder.CornerRadius = new CornerRadius(0);
            PreviewTaskbarBorder.Background = new SolidColorBrush(Color.FromArgb(215, 24, 26, 32));
            PreviewTaskbarBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(60, 255, 255, 255));
            PreviewTaskbarBorder.BorderThickness = new Thickness(0, 1, 0, 0);

            var nativeDock = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            nativeDock.Children.Add(BuildSystemGlyphButton("\uE700", Brushes.DeepSkyBlue));
            nativeDock.Children.Add(new TextBlock
            {
                Text = "Barre native Windows",
                Foreground = new SolidColorBrush(Color.FromArgb(180, 255, 255, 255)),
                FontSize = 13,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10, 0, 0, 0),
            });
            PreviewTaskbarInner.Children.Add(nativeDock);
            return;
        }

        bool isVertical = !TaskbarGeometry.IsHorizontal(settings.Position);
        double lengthPct = Math.Clamp(settings.LengthPercent, 25, 100) / 100.0;
        double screenSpan = isVertical ? ScreenCanvas.Height : ScreenCanvas.Width;
        double totalLength = Math.Max(240, screenSpan * lengthPct);
        double barLength = settings.LengthPercent >= 99 ? double.NaN : totalLength;
        double resolvedLength = double.IsNaN(barLength) ? screenSpan : barLength;

        bool canvasShape = TaskbarGeometry.UsesCanvasBackground(settings.Shape);
        double edgeMargin = canvasShape ? 0 : settings.Shape switch
        {
            TaskbarShape.Dock => 10,
            TaskbarShape.Pill => 6,
            _ => 0,
        };

        PreviewTaskbarBorder.Margin = settings.Position switch
        {
            TaskbarPosition.Bottom => new Thickness(edgeMargin, 0, edgeMargin, edgeMargin),
            TaskbarPosition.Top => new Thickness(edgeMargin, edgeMargin, edgeMargin, 0),
            TaskbarPosition.Left => new Thickness(edgeMargin, edgeMargin, 0, edgeMargin),
            TaskbarPosition.Right => new Thickness(0, edgeMargin, edgeMargin, edgeMargin),
            _ => new Thickness(edgeMargin),
        };

        if (isVertical)
        {
            PreviewTaskbarBorder.Width = thickness;
            PreviewTaskbarBorder.MinWidth = thickness;
            PreviewTaskbarBorder.MaxWidth = thickness;
            // Libérer les contraintes hauteur héritées de l'état horizontal précédent
            PreviewTaskbarBorder.MinHeight = 0;
            PreviewTaskbarBorder.MaxHeight = double.PositiveInfinity;
            PreviewTaskbarBorder.Height = barLength;
            PreviewTaskbarBorder.HorizontalAlignment = settings.Position == TaskbarPosition.Left
                ? HorizontalAlignment.Left
                : HorizontalAlignment.Right;
            PreviewTaskbarBorder.VerticalAlignment = double.IsNaN(barLength)
                ? VerticalAlignment.Stretch
                : VerticalAlignment.Center;
        }
        else
        {
            PreviewTaskbarBorder.Height = thickness;
            PreviewTaskbarBorder.MinHeight = thickness;
            PreviewTaskbarBorder.MaxHeight = thickness;
            // Libérer les contraintes largeur héritées de l'état vertical précédent
            PreviewTaskbarBorder.MinWidth = 0;
            PreviewTaskbarBorder.MaxWidth = double.PositiveInfinity;
            PreviewTaskbarBorder.Width = barLength;
            PreviewTaskbarBorder.VerticalAlignment = settings.Position == TaskbarPosition.Top
                ? VerticalAlignment.Top
                : VerticalAlignment.Bottom;
            PreviewTaskbarBorder.HorizontalAlignment = double.IsNaN(barLength)
                ? HorizontalAlignment.Stretch
                : HorizontalAlignment.Center;
        }

        PreviewTaskbarBorder.ClipToBounds = true;

        double radius = TaskbarGeometry.GetCornerRadiusDip(settings.Shape, thickness);
        PreviewTaskbarBorder.CornerRadius = new CornerRadius(radius);

        Color baseColor = ParseHexOrDefault(settings.ColorHex, Color.FromRgb(35, 39, 51));
        byte alpha = (byte)Math.Clamp((int)Math.Round(settings.OpacityPercent * 2.55), 25, 255);
        var baseBrush = new SolidColorBrush(Color.FromArgb(alpha, baseColor.R, baseColor.G, baseColor.B));

        if (canvasShape)
        {
            PreviewTaskbarBorder.Background = Brushes.Transparent;
            PreviewTaskbarBorder.BorderBrush = Brushes.Transparent;
            PreviewTaskbarBorder.BorderThickness = new Thickness(0);
            PreviewTaskbarBorder.Effect = null;
        }
        else
        {
            PreviewTaskbarBorder.Background = baseBrush;
            // Bordure subtile pour toutes les formes non-canvas (comme la vraie barre)
            PreviewTaskbarBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(30, 255, 255, 255));
            PreviewTaskbarBorder.BorderThickness = new Thickness(1);

            // Ombre portée pour Dock et Pill pour bien montrer l'effet flottant
            if (settings.Shape == TaskbarShape.Dock)
            {
                PreviewTaskbarBorder.Effect = new DropShadowEffect
                {
                    Color = Colors.Black,
                    BlurRadius = 16,
                    ShadowDepth = 2,
                    Opacity = 0.35,
                    Direction = 270
                };
            }
            else if (settings.Shape == TaskbarShape.Pill)
            {
                PreviewTaskbarBorder.Effect = new DropShadowEffect
                {
                    Color = Colors.Black,
                    BlurRadius = 12,
                    ShadowDepth = 1,
                    Opacity = 0.25,
                    Direction = 270
                };
            }
            else
            {
                PreviewTaskbarBorder.Effect = null;
            }
        }

        // Icônes : mêmes jetons, ordre, taille et marges que la barre custom.
        double iconSize = CustomTaskbarWindow.GetIconSize(settings);
        var trayIcons = ResolveTrayPreviewIcons(settings);
        var trayPanel = BuildTrayPanel(trayIcons, isVertical);
        var clock = BuildClock(settings, thickness, isVertical);
        double contentWidth = isVertical ? thickness - 4 : resolvedLength - 16;
        double contentHeight = isVertical ? resolvedLength - 16 : thickness - 4;
        var iconsGroup = BuildIconsGroup(settings, iconSize, isVertical, contentWidth, contentHeight);

        // Contenu : icônes | zone de notification | horloge (mêmes colonnes/rows que la barre réelle).
        var contentGrid = new Grid();
        if (isVertical)
        {
            contentGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            contentGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            contentGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(iconsGroup, 0);
            Grid.SetRow(trayPanel, 1);
            Grid.SetRow(clock, 2);
            contentGrid.Margin = new Thickness(2, 8, 2, 8);
        }
        else
        {
            contentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            contentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            contentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(iconsGroup, 0);
            Grid.SetColumn(trayPanel, 1);
            Grid.SetColumn(clock, 2);
            contentGrid.Margin = new Thickness(8, 2, 8, 2);
        }
        contentGrid.Children.Add(iconsGroup);
        contentGrid.Children.Add(trayPanel);
        contentGrid.Children.Add(clock);

        var layoutGrid = new Grid();
        if (canvasShape)
        {
            var shapeCanvas = BuildCanvasShapeBackground(settings, resolvedLength, thickness, baseColor, alpha, radius);
            layoutGrid.Children.Add(shapeCanvas);
        }
        layoutGrid.Children.Add(contentGrid);

        PreviewTaskbarInner.Children.Add(layoutGrid);
    }

    private sealed record TaskbarItem(string Token, string Kind, int Index, int RunningOrder, Func<UIElement> Create);

    private FrameworkElement BuildIconsGroup(TaskbarSettings settings, double iconSize, bool isVertical, double contentWidth, double contentHeight)
    {
        var windows = RunningWindowTracker.Refresh();
        IntPtr foregroundHandle = RunningWindowTracker.GetForegroundWindowHandle();

        var items = new List<TaskbarItem>();
        int index = 0;
        if (settings.ShowWindowsButton)
        {
            items.Add(new TaskbarItem("sys:windows", "sys", index++, 0,
                () => CreateSystemButton(CustomTaskbarWindow.BuildWindowsLogo(iconSize), iconSize)));
        }
        if (settings.ShowTaskViewButton)
        {
            items.Add(new TaskbarItem("sys:taskview", "sys", index++, 0,
                () => CreateSystemButton(CustomTaskbarWindow.BuildTaskViewIcon(iconSize), iconSize)));
        }
        var matchedHandles = new HashSet<long>();
        foreach (var pin in settings.PinnedApps)
        {
            var matches = windows.Where(w => CustomTaskbarWindow.MatchesPinned(pin, w)).ToList();
            foreach (var match in matches) matchedHandles.Add(match.Handle.ToInt64());
            bool isForeground = matches.Any(m => m.Handle == foregroundHandle);
            items.Add(new TaskbarItem(CustomTaskbarWindow.PinToken(pin), "pin", index++, 0,
                () => CreateAppButton(pin.EffectiveTargetPath, pin.Path, pin.DisplayName, matches.Count, iconSize, isForeground)));
        }

        int runningOrder = 0;
        foreach (var window in windows)
        {
            if (matchedHandles.Contains(window.Handle.ToInt64())) continue;
            bool isForeground = window.Handle == foregroundHandle;
            items.Add(new TaskbarItem(CustomTaskbarWindow.RunToken(window), "run", index++, runningOrder,
                () => CreateAppButton(window.IconPath, null, window.Title, 1, iconSize, isForeground)));
            runningOrder++;
        }

        // Même ordre que la barre réelle : jetons IconOrder, puis systèmes/épinglés,
        // puis fenêtres (ordre d'apparition), avec séparateur avant la 1re fenêtre.
        var orderIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < settings.IconOrder.Count; i++)
        {
            string token = settings.IconOrder[i];
            if (!string.IsNullOrWhiteSpace(token) && !orderIndex.ContainsKey(token))
                orderIndex[token] = i;
        }

        var sorted = items
            .OrderBy(t => orderIndex.TryGetValue(t.Token, out int idx) ? idx : int.MaxValue)
            .ThenBy(t => t.Kind == "run" ? 1 : 0)
            .ThenBy(t => t.Kind == "run" ? t.RunningOrder : 0)
            .ThenBy(t => t.Index)
            .ToList();

        // Alignement Custom : grille absolue (mêmes cellules que la barre réelle),
        // pas de flux. Placements enregistrés snapés sur la grille, occupés = auto.
        if (settings.Alignment == TaskbarAlignment.Custom)
            return BuildCustomIconsGroup(sorted, settings, iconSize, isVertical, contentWidth, contentHeight);

        var iconsPanel = new StackPanel
        {
            Orientation = isVertical ? Orientation.Vertical : Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = isVertical
                ? HorizontalAlignment.Center
                : (settings.Alignment == TaskbarAlignment.Center ? HorizontalAlignment.Center : HorizontalAlignment.Left),
        };

        bool hasPin = sorted.Any(t => t.Kind == "pin");
        bool separatorPlaced = false;
        foreach (var item in sorted)
        {
            if (item.Kind == "run" && hasPin && !separatorPlaced)
            {
                iconsPanel.Children.Add(MakeTaskbarSeparator(isVertical));
                separatorPlaced = true;
            }
            var element = item.Create();
            if (element is Button button && (item.Kind == "pin" || item.Kind == "run") && _allowTaskbarDrag)
                AttachTaskbarFlowDrag(button, item.Token, iconsPanel, settings);
            iconsPanel.Children.Add(element);
        }

        var inner = new StackPanel
        {
            Orientation = isVertical ? Orientation.Vertical : Orientation.Horizontal,
            VerticalAlignment = isVertical
                ? (settings.Alignment == TaskbarAlignment.Center ? VerticalAlignment.Center : VerticalAlignment.Top)
                : VerticalAlignment.Center,
            HorizontalAlignment = isVertical
                ? HorizontalAlignment.Center
                : (settings.Alignment == TaskbarAlignment.Center ? HorizontalAlignment.Center : HorizontalAlignment.Left),
        };
        inner.Children.Add(iconsPanel);

        return new ScrollViewer
        {
            Content = inner,
            HorizontalScrollBarVisibility = isVertical ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = isVertical ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto,
            VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
    }

    /// <summary>
    /// Alignement Custom : grille absolue identique à la barre réelle
    /// (cellule = icône + espacement, placement snapé, cellule occupée → auto).
    /// </summary>
    private FrameworkElement BuildCustomIconsGroup(
        List<TaskbarItem> sorted,
        TaskbarSettings settings,
        double iconSize,
        bool isVertical,
        double canvasWidth,
        double canvasHeight)
    {
        var canvas = new Canvas
        {
            Width = canvasWidth,
            Height = canvasHeight,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
        };

        double cellSize = Math.Max(1, iconSize + settings.IconSpacingDip);
        double canvasAlong = isVertical ? canvasHeight : canvasWidth;
        int maxCells = Math.Max(1, (int)(canvasAlong / cellSize));
        double centeredCross = Math.Max(0, (isVertical ? canvasWidth : canvasHeight - iconSize) / 2);
        var occupied = new HashSet<int>();
        int cellIndex = 0;

        foreach (var item in sorted)
        {
            var button = (Button)item.Create();
            button.Margin = new Thickness(0);
            button.Tag = item.Token;

            var placement = settings.IconPlacements?
                .FirstOrDefault(p => string.Equals(p.Token, item.Token, StringComparison.OrdinalIgnoreCase));

            double gridX = placement?.X ?? (cellIndex * cellSize);
            bool valid = placement is not null;
            if (valid)
            {
                int snapped = (int)Math.Round(gridX / cellSize);
                snapped = Math.Clamp(snapped, 0, maxCells - 1);
                gridX = snapped * cellSize;
                if (occupied.Contains(snapped)) valid = false;
            }

            if (!valid)
            {
                int idx = cellIndex % maxCells;
                int attempts = 0;
                while (occupied.Contains(idx) && attempts < maxCells + sorted.Count)
                {
                    cellIndex++;
                    idx = cellIndex % maxCells;
                    attempts++;
                }
                gridX = idx * cellSize;
                occupied.Add(idx);
            }
            else
            {
                occupied.Add((int)Math.Round(gridX / cellSize));
            }

            double along = Math.Max(0, gridX);
            if (isVertical)
            {
                Canvas.SetTop(button, along);
                Canvas.SetLeft(button, centeredCross);
            }
            else
            {
                Canvas.SetLeft(button, along);
                Canvas.SetTop(button, centeredCross);
            }
            if ((item.Kind == "pin" || item.Kind == "run") && _allowTaskbarDrag)
                AttachTaskbarCustomDrag(button, item.Token, canvas, iconSize, settings.IconSpacingDip, settings);
            canvas.Children.Add(button);
            cellIndex++;
        }

        return canvas;
    }

    private static Button CreateSystemButton(UIElement icon, double iconSize) => new()
    {
        Width = iconSize,
        Height = iconSize,
        Margin = new Thickness(2),
        Background = new SolidColorBrush(Colors.Transparent),
        BorderThickness = new Thickness(0),
        Focusable = false,
        Content = icon,
    };

    private static Button CreateAppButton(string? primaryPath, string? fallbackPath, string displayName, int runningCount, double iconSize, bool isForeground) => new()
    {
        Width = iconSize,
        Height = iconSize,
        Margin = new Thickness(2),
        Background = new SolidColorBrush(Color.FromArgb(isForeground ? (byte)42 : (byte)0, 255, 255, 255)),
        BorderThickness = new Thickness(0),
        Focusable = false,
        Content = CustomTaskbarWindow.BuildIconBlock(primaryPath, fallbackPath, displayName, runningCount, iconSize),
        ToolTip = displayName,
    };

    private static Border MakeTaskbarSeparator(bool vertical) => new()
    {
        Background = new SolidColorBrush(Color.FromArgb(60, 255, 255, 255)),
        Margin = new Thickness(6),
        Width = vertical ? double.NaN : 1,
        Height = vertical ? 1 : double.NaN,
        VerticalAlignment = VerticalAlignment.Stretch,
        HorizontalAlignment = HorizontalAlignment.Stretch,
    };

    private static TextBlock BuildClock(TaskbarSettings settings, double thickness, bool isVertical)
    {
        var now = DateTime.Now;
        string timePart = settings.ShowTime ? now.ToString("HH:mm") : "";
        string datePart = settings.ShowDate ? (isVertical ? now.ToString("dd/MM") : now.ToString("d")) : "";

        return new TextBlock
        {
            Text = string.Join("\n", new[] { timePart, datePart }.Where(s => s.Length > 0)),
            Foreground = Brushes.White,
            FontSize = 11.5,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(6, 0, 6, 0),
        };
    }

    /// <summary>
    /// Dessine la zone de notification à partir des icônes réellement affichées
    /// par la barre custom (bitmaps identiques, batterie régénérée). Repli registre
    /// si la barre n'a pas encore construit son panneau.
    /// </summary>
    private StackPanel BuildTrayPanel(IReadOnlyList<CustomTaskbarWindow.TrayPreviewIcon> trayIcons, bool isVertical)
    {
        var panel = new StackPanel
        {
            Orientation = isVertical ? Orientation.Vertical : Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0),
        };

        foreach (var trayIcon in trayIcons)
        {
            // Mêmes tailles que les boutons réels de la zone de notification
            // (largeur physique / échelle, hauteur de barre) et marges de 1 DIP.
            double w = trayIcon.Width > 0 ? trayIcon.Width : 24;
            double h = trayIcon.Height > 0 ? trayIcon.Height : 24;

            UIElement content;
            if (trayIcon.IsBattery)
            {
                content = CustomTaskbarWindow.BuildBatteryIcon(SystemStatusService.GetBattery(), w, h);
            }
            else if (trayIcon.Icon is not null)
            {
                content = new Grid
                {
                    Width = w,
                    Height = h,
                    Children =
                    {
                        new Image
                        {
                            Source = trayIcon.Icon,
                            Width = 24,
                            Height = 24,
                            Stretch = Stretch.Uniform,
                            HorizontalAlignment = HorizontalAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Center,
                            IsHitTestVisible = false,
                        },
                    },
                };
            }
            else
            {
                content = new TextBlock
                {
                    Text = trayIcon.Glyph ?? "?",
                    FontSize = 15,
                    Foreground = Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    IsHitTestVisible = false,
                };
            }

            var border = new Border
            {
                Width = w,
                Height = h,
                Margin = new Thickness(1),
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                Child = content,
            };
            border.MouseLeftButtonDown += (_, e) =>
            {
                e.Handled = true;
                NotificationsClicked?.Invoke(this, EventArgs.Empty);
            };
            border.MouseRightButtonDown += (_, e) =>
            {
                e.Handled = true;
                NotificationsClicked?.Invoke(this, EventArgs.Empty);
            };
            panel.Children.Add(border);
        }

        return panel;
    }

    /// <summary>
    /// Icônes pour l'aperçu : priorité à la barre custom (vérité affichée), sinon
    /// registre (snapshots PNG, sans UIA qui peut bloquer ~60 s si la barre native
    /// est masquée). Cache par signature pour ne pas réénumérer à chaque rafraîchissement.
    /// </summary>
    private IReadOnlyList<CustomTaskbarWindow.TrayPreviewIcon> ResolveTrayPreviewIcons(TaskbarSettings settings)
    {
        var result = new List<CustomTaskbarWindow.TrayPreviewIcon>();
        ImageSource? deskSphereIcon = null;
        var provider = _trayIconProvider?.Invoke();
        if (provider is { Count: > 0 })
        {
            foreach (var icon in provider)
            {
                switch (icon.SyntheticKind)
                {
                    case "chevron":
                    case "qs":
                        // Synthétiques live : remplacés ci-dessous selon les réglages en attente.
                        break;
                    case "desksphere":
                        // Mémoriser le logo réel pour l'aperçu (l'icône système est masquée).
                        deskSphereIcon = icon.Icon ?? deskSphereIcon;
                        break;
default:
                        // En mode « zone cachées », les icônes de débordement /
                        // cachées ne sont pas rendues : le chevron les représente.
                        // En mode « toutes les icônes », elles sont incluses.
                        if (icon.IsHiddenZone && settings.HiddenIconsMode == HiddenIconsMode.ShowHiddenArea)
                            break;
                        // En mode « cercle unique », les cartes réseau/son/
                        // batterie sont remplacées par le bouton synthétique.
                        if (settings.QuickSettingsMode == QuickSettingsMode.Circle
                            && icon.Kind is CustomTaskbarWindow.TrayKind.Volume
                                        or CustomTaskbarWindow.TrayKind.Battery
                                        or CustomTaskbarWindow.TrayKind.Network)
                            break;
                        result.Add(icon);
                        break;
                    }
            }
        }
        else
        {
            foreach (var trayButton in GetTrayPreviewIcons(settings))
            {
                var kind = CustomTaskbarWindow.ClassifyTrayButton(trayButton);
                if (kind == CustomTaskbarWindow.TrayKind.Hidden) continue;
                if (settings.QuickSettingsMode == QuickSettingsMode.Circle
                    && kind is CustomTaskbarWindow.TrayKind.Volume
                            or CustomTaskbarWindow.TrayKind.Battery
                            or CustomTaskbarWindow.TrayKind.Network)
                    continue;
                if (kind == CustomTaskbarWindow.TrayKind.Battery)
                {
                    result.Add(new CustomTaskbarWindow.TrayPreviewIcon(null, true));
                }
                else
                {
                    result.Add(new CustomTaskbarWindow.TrayPreviewIcon(
                        DecodeIconSnapshot(trayButton.IconSnapshot),
                        false,
                        CustomTaskbarWindow.FallbackGlyph(trayButton)));
                }
            }
        }

        // Synthétiques selon les RÉGLAGES EN ATTENTE (pas l'état appliqué).
        if (settings.HiddenIconsMode != _lastPreviewHiddenMode)
        {
            _lastPreviewHiddenMode = settings.HiddenIconsMode;
            FileLog.Write("preview", $"Preview hiddenMode={settings.HiddenIconsMode} icones={result.Count} cached={result.Count(i => i.IsHiddenZone)} chevron={result.Any(i => i.Glyph == "⌃")}");
        }
        if (settings.HiddenIconsMode == HiddenIconsMode.ShowHiddenArea)
            result.Add(new CustomTaskbarWindow.TrayPreviewIcon(null, false, "⌃"));
        if (settings.QuickSettingsMode == QuickSettingsMode.Circle)
            result.Add(new CustomTaskbarWindow.TrayPreviewIcon(null, false, "⚪"));
        if (settings.HiddenIconsMode == HiddenIconsMode.ShowHiddenArea)
            result.Add(new CustomTaskbarWindow.TrayPreviewIcon(deskSphereIcon ?? LoadDeskSphereIcon(), false, null));

        return result;
    }

    private static ImageSource? _deskSphereIcon;
    private HiddenIconsMode? _lastPreviewHiddenMode;

    private static ImageSource? LoadDeskSphereIcon()
    {
        if (_deskSphereIcon is not null) return _deskSphereIcon;
        try
        {
            var bmp = new BitmapImage(new Uri("pack://application:,,,/Resources/icon.png", UriKind.Absolute));
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            _deskSphereIcon = bmp;
        }
        catch
        {
            _deskSphereIcon = null;
        }
        return _deskSphereIcon;
    }

    /// <summary>
    /// Icônes tray réellement promues, lues dans le registre (rapide, sans UIA :
    /// l'énumération UIA peut bloquer ~60 s quand la barre native est masquée).
    /// Cache par signature pour ne pas réénumérer à chaque rafraîchissement.
    /// </summary>
    private IReadOnlyList<TrayButtonInfo> GetTrayPreviewIcons(TaskbarSettings settings)
    {
        var all = NativeTrayService.GetRegistryButtons();
        // En mode « toutes les icônes », les entrées marquées cachées au
        // registre sont incluses (avec leur snapshot PNG) ; sinon seules les
        // icônes promues sont affichées, le chevron représentant le reste.
        var visible = all.Where(b => settings.HiddenIconsMode == HiddenIconsMode.ShowAllIcons
                                   || b.IsPromoted != 0).ToList();
        string signature = string.Join("|", visible.Select(b => $"{b.ExecutablePath}|{b.Name}|{b.IsPromoted}|{settings.HiddenIconsMode}"));

        if (_trayPreviewIcons is null || !string.Equals(signature, _trayPreviewSignature, StringComparison.Ordinal))
        {
            _trayPreviewIcons = visible
                .Where(b => !CustomTaskbarWindow.IsDeskSphereTrayIcon(b))
                .Where(b => !((b.Name ?? "").ToLowerInvariant().Contains("actioncenter")
                              || (b.Name ?? "").ToLowerInvariant().Contains("centre de notifications")))
                .ToList();
            _trayPreviewSignature = signature;
        }

        return _trayPreviewIcons;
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
        catch
        {
            return null;
        }
    }

    private static Border BuildSystemGlyphButton(string glyph, Brush color, double size = 26)
    {
        return new Border
        {
            Width = size + 6,
            Height = size + 6,
            CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(Color.FromArgb(35, 255, 255, 255)),
            Child = new TextBlock
            {
                Text = glyph,
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = size * 0.68,
                Foreground = color,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
    }

    private static Canvas BuildCanvasShapeBackground(
        TaskbarSettings settings,
        double length,
        double thick,
        Color baseColor,
        byte alpha,
        double radius)
    {
        bool horizontal = TaskbarGeometry.IsHorizontal(settings.Position);
        double w = horizontal ? length : thick;
        double h = horizontal ? thick : length;
        var canvas = new Canvas { Width = w, Height = h, IsHitTestVisible = false };

        var baseBrush = new SolidColorBrush(Color.FromArgb(alpha, baseColor.R, baseColor.G, baseColor.B));

        if (settings.Shape == TaskbarShape.Parallelepiped)
        {
            var lightBrush = new SolidColorBrush(Color.FromArgb(
                alpha,
                (byte)Math.Round(baseColor.R + ((255 - baseColor.R) * 0.28)),
                (byte)Math.Round(baseColor.G + ((255 - baseColor.G) * 0.28)),
                (byte)Math.Round(baseColor.B + ((255 - baseColor.B) * 0.28))));
            var darkBrush = new SolidColorBrush(Color.FromArgb(
                alpha,
                (byte)Math.Round(baseColor.R * 0.62),
                (byte)Math.Round(baseColor.G * 0.62),
                (byte)Math.Round(baseColor.B * 0.62)));

            double chamfer = Math.Clamp(length * 0.012, 8, 26);
            double band = Math.Clamp(thick * 0.2, 5, 16);

            Point Map(double uPx, double vPx)
            {
                if (horizontal)
                {
                    double y = settings.Position == TaskbarPosition.Bottom ? vPx : thick - vPx;
                    return new Point(uPx, y);
                }
                double x = settings.Position == TaskbarPosition.Left ? thick - vPx : vPx;
                return new Point(x, uPx);
            }

            void AddBand(double v0, double v1, bool chamferTop, bool chamferBottom, Brush fill)
            {
                var points = new PointCollection
                {
                    Map(chamferTop ? chamfer : 0, v0),
                    Map(length - (chamferTop ? chamfer : 0), v0),
                    Map(length - (chamferBottom ? chamfer : 0), v1),
                    Map(chamferBottom ? chamfer : 0, v1),
                };
                canvas.Children.Add(new Polygon { Points = points, Fill = fill, StrokeThickness = 0 });
            }

            AddBand(0, band, chamferTop: true, chamferBottom: false, lightBrush);
            AddBand(band, thick - band, chamferTop: false, chamferBottom: false, baseBrush);
            AddBand(thick - band, thick, chamferTop: false, chamferBottom: true, darkBrush);
        }
        else
        {
            int segments = Math.Max(2, TaskbarGeometry.GetSegmentCount(settings.Shape));
            double insetCross = 5;
            double gap = 12;
            double segRadius = Math.Min(radius, Math.Max(0, (thick - (2 * insetCross)) / 2));
            double usable = Math.Max(40, length - 16 - (gap * (segments - 1)));
            double segLen = usable / segments;

            for (int i = 0; i < segments; i++)
            {
                double u = 8 + (i * (segLen + gap));
                var rect = new Rectangle
                {
                    Width = horizontal ? segLen : Math.Max(12, thick - (2 * insetCross)),
                    Height = horizontal ? Math.Max(12, thick - (2 * insetCross)) : segLen,
                    RadiusX = segRadius,
                    RadiusY = segRadius,
                    Fill = baseBrush,
                };
                Canvas.SetLeft(rect, horizontal ? u : insetCross);
                Canvas.SetTop(rect, horizontal ? insetCross : u);
                canvas.Children.Add(rect);
            }
        }

        return canvas;
    }

    private static Color ParseHexOrDefault(string? hex, Color fallback)
    {
        if (string.IsNullOrWhiteSpace(hex)) return fallback;
        try
        {
            return (Color)ColorConverter.ConvertFromString(hex);
        }
        catch
        {
            return fallback;
        }
    }

    private void WallpaperLayer_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        WallpaperClicked?.Invoke(this, EventArgs.Empty);
    }

    private void TaskbarHost_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        TaskbarClicked?.Invoke(this, EventArgs.Empty);
    }

    private void NotificationsHost_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        NotificationsClicked?.Invoke(this, EventArgs.Empty);
    }
}

public sealed record PreviewIconEntry(
    string Name,
    ImageSource? Icon,
    double? X = null,
    double? Y = null,
    bool ExactPosition = false,
    string? SourceName = null);
