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

namespace DeskSphere.App;

public enum PreviewSection
{
    Wallpaper,
    Icons,
    Taskbar,
}

/// <summary>
/// Aperçu fidèle et interactif du bureau sélectionné (fond d'écran, icônes visibles, barre des tâches).
/// </summary>
public partial class DesktopPreviewControl : UserControl
{
    public event EventHandler? WallpaperClicked;
    public event EventHandler? IconsClicked;
    public event EventHandler? TaskbarClicked;

    private PreviewSection _activeSection = PreviewSection.Wallpaper;
    private string? _lastWallpaperPath;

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

    public void SetActiveSection(PreviewSection section)
    {
        _activeSection = section;
        WallpaperSelectionRing.Visibility = section == PreviewSection.Wallpaper ? Visibility.Visible : Visibility.Collapsed;
        IconsSelectionRing.Visibility = section == PreviewSection.Icons ? Visibility.Visible : Visibility.Collapsed;
        UpdateTaskbarHighlight();
    }

    public void Render(
        string? wallpaperPath,
        IReadOnlyList<PreviewIconEntry> visibleIcons,
        TaskbarSettings taskbarSettings,
        Func<string, ImageSource?> iconExtractor)
    {
        RenderWallpaper(wallpaperPath);
        RenderIcons(visibleIcons);
        RenderTaskbar(taskbarSettings, iconExtractor);
        SetActiveSection(_activeSection);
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
            double x;
            double y;
            if (entry.X.HasValue && entry.Y.HasValue)
            {
                x = Math.Clamp(entry.X.Value, 8, Math.Max(8, canvasW - cellW));
                y = Math.Clamp(entry.Y.Value, 8, Math.Max(8, canvasH - cellH));
            }
            else
            {
                x = autoX;
                y = autoY;
                autoY += cellH;
                if (autoY + cellH > maxY)
                {
                    autoY = startY;
                    autoX += cellW;
                }
            }

            var tile = BuildDesktopIconTile(entry);
            tile.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                IconsClicked?.Invoke(this, EventArgs.Empty);
            };
            Canvas.SetLeft(tile, x);
            Canvas.SetTop(tile, y);
            IconsLayer.Children.Add(tile);

            maxIconRight = Math.Max(maxIconRight, x + cellW);
            maxIconBottom = Math.Max(maxIconBottom, y + cellH);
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

    private static StackPanel BuildDesktopIconTile(PreviewIconEntry entry)
    {
        var panel = new StackPanel
        {
            Width = 92,
            Margin = new Thickness(4),
            HorizontalAlignment = HorizontalAlignment.Center,
            Cursor = Cursors.Hand,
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

    private void RenderTaskbar(TaskbarSettings settings, Func<string, ImageSource?> iconExtractor)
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
        double thickness = Math.Clamp(settings.EffectiveHeightDip, 36, 104);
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
            PreviewTaskbarBorder.Width = barLength;
            PreviewTaskbarBorder.VerticalAlignment = settings.Position == TaskbarPosition.Top
                ? VerticalAlignment.Top
                : VerticalAlignment.Bottom;
            PreviewTaskbarBorder.HorizontalAlignment = double.IsNaN(barLength)
                ? HorizontalAlignment.Stretch
                : HorizontalAlignment.Center;
        }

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

        // Icônes de la barre
        var iconsPanel = new StackPanel
        {
            Orientation = isVertical ? Orientation.Vertical : Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = settings.Alignment == TaskbarAlignment.Center
                ? HorizontalAlignment.Center
                : (isVertical ? HorizontalAlignment.Center : HorizontalAlignment.Left),
            Margin = new Thickness(10, 6, 10, 6),
        };

        double iconSize = Math.Clamp(settings.ThicknessDip * 0.56, 20, 44);
        double spacing = Math.Clamp(settings.IconSpacingDip, 2, 24);
        Thickness itemMargin = isVertical ? new Thickness(0, spacing / 2, 0, spacing / 2) : new Thickness(spacing / 2, 0, spacing / 2, 0);

        if (settings.ShowWindowsButton)
        {
            var winBtn = BuildSystemGlyphButton("\uE700", Brushes.DeepSkyBlue, iconSize);
            winBtn.Margin = itemMargin;
            iconsPanel.Children.Add(winBtn);
        }
        if (settings.ShowStartButton)
        {
            var dsBtn = BuildSystemGlyphButton("\uE80F", TryFindResource("DsAccent") as Brush ?? Brushes.MediumSlateBlue, iconSize);
            dsBtn.Margin = itemMargin;
            iconsPanel.Children.Add(dsBtn);
        }
        if (settings.ShowTaskViewButton)
        {
            var tvBtn = BuildSystemGlyphButton("\uE7C4", Brushes.LightGray, iconSize);
            tvBtn.Margin = itemMargin;
            iconsPanel.Children.Add(tvBtn);
        }

        foreach (var app in settings.PinnedApps)
        {
            var imgSource = iconExtractor(app.EffectiveTargetPath);
            if (imgSource is not null)
            {
                iconsPanel.Children.Add(new Image
                {
                    Source = imgSource,
                    Width = iconSize,
                    Height = iconSize,
                    Margin = itemMargin,
                    Stretch = Stretch.Uniform,
                    ToolTip = app.DisplayName,
                });
            }
            else
            {
                iconsPanel.Children.Add(new Border
                {
                    Width = iconSize,
                    Height = iconSize,
                    CornerRadius = new CornerRadius(6),
                    Background = new SolidColorBrush(Color.FromArgb(120, 255, 255, 255)),
                    Margin = itemMargin,
                    ToolTip = app.DisplayName,
                });
            }
        }

        var layoutGrid = new Grid();
        if (canvasShape)
        {
            var shapeCanvas = BuildCanvasShapeBackground(settings, resolvedLength, thickness, baseColor, alpha, radius);
            layoutGrid.Children.Add(shapeCanvas);
        }
        layoutGrid.Children.Add(iconsPanel);

        // Horloge système à droite / en bas
        var clock = new TextBlock
        {
            Text = DateTime.Now.ToString("HH:mm"),
            Foreground = Brushes.White,
            FontSize = 14,
            FontWeight = FontWeights.Medium,
            Margin = new Thickness(14, 8, 14, 8),
            HorizontalAlignment = isVertical ? HorizontalAlignment.Center : HorizontalAlignment.Right,
            VerticalAlignment = isVertical ? VerticalAlignment.Bottom : VerticalAlignment.Center,
        };
        layoutGrid.Children.Add(clock);

        PreviewTaskbarInner.Children.Add(layoutGrid);
        UpdateTaskbarHighlight();
    }

    private void UpdateTaskbarHighlight()
    {
        // Sauvegarder l'effet courant (ombre pour Dock/Pill)
        var currentEffect = PreviewTaskbarBorder.Effect;

        if (_activeSection == PreviewSection.Taskbar)
        {
            PreviewTaskbarBorder.BorderBrush = TryFindResource("DsAccent") as Brush ?? Brushes.CornflowerBlue;
            PreviewTaskbarBorder.BorderThickness = new Thickness(3);
        }
        else
        {
            PreviewTaskbarBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(30, 255, 255, 255));
            PreviewTaskbarBorder.BorderThickness = new Thickness(1);
        }

        // Restaurer l'effet (ombre pour Dock/Pill)
        PreviewTaskbarBorder.Effect = currentEffect;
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

    private void WallpaperLayer_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        WallpaperClicked?.Invoke(this, EventArgs.Empty);
    }

    private void IconsLayer_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        IconsClicked?.Invoke(this, EventArgs.Empty);
    }

    private void TaskbarHost_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        TaskbarClicked?.Invoke(this, EventArgs.Empty);
    }
}

public sealed record PreviewIconEntry(
    string Name,
    ImageSource? Icon,
    double? X = null,
    double? Y = null);
