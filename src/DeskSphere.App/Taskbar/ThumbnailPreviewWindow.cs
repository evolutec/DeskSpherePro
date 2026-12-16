using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DeskSphere.Core;

namespace DeskSphere.App.Taskbar;

/// <summary>
/// Aperçu miniature d'une fenêtre au survol, rendu par PrintWindow :
/// le contenu de la fenêtre source est capturé directement (sans fond d'écran
/// autour, sans rendu noir quand la fenêtre n'est pas maximisée).
/// Jamais activée, toujours au premier plan.
/// </summary>
public sealed class ThumbnailPreviewWindow : Window, IDisposable
{
    private const int HeaderHeightDip = 20;
    private const int MarginDip = 4;

    /// <summary>Cache mémoire des captures de fenêtres visibles : clé = handle HWND.</summary>
    private static readonly Dictionary<IntPtr, (BitmapSource Image, int Width, int Height)> _visibleCache = new();

    /// <summary>Enregistre la capture d'une fenêtre visible pour réutilisation si celle-ci est réduite/occluse plus tard.</summary>
    public static void UpdateVisibleCache(IntPtr hwnd, BitmapSource image, int width, int height)
    {
        try
        {
            _visibleCache[hwnd] = (image, width, height);
        }
        catch { /* cache optionnel */ }
    }

    private readonly IntPtr _sourceHandle;
    private readonly bool _trayMode;
    private readonly int _traySourceLeft;
    private readonly int _traySourceTop;
    private readonly int _traySourceRight;
    private readonly int _traySourceBottom;

    public ThumbnailPreviewWindow(IntPtr sourceHandle, string title, double widthDip, double heightDip)
        : this(sourceHandle, title, widthDip, heightDip, trayMode: false, 0, 0, 0, 0, "")
    {
    }

    /// <summary>Variante tray : capture PrintWindow d'un sous-rectangle de la fenêtre source (bouton natif), sans en-tête.</summary>
    public ThumbnailPreviewWindow(IntPtr sourceHandle, string title, double widthDip, double heightDip,
        bool trayMode, int sourceLeftPx, int sourceTopPx, int sourceRightPx, int sourceBottomPx, string fallbackGlyph)
    {
        _trayMode = trayMode;
        _traySourceLeft = sourceLeftPx;
        _traySourceTop = sourceTopPx;
        _traySourceRight = sourceRightPx;
        _traySourceBottom = sourceBottomPx;
        _sourceHandle = sourceHandle;
        Title = title;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = false;
        Background = new SolidColorBrush(Color.FromArgb(255, 24, 28, 38));
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Width = widthDip;
        Height = heightDip;
        Focusable = false;

        if (trayMode)
        {
            var fallback = new TextBlock
            {
                Text = fallbackGlyph.Length > 0 ? fallbackGlyph : (title.Length > 0 ? title[..1] : "?"),
                Foreground = Brushes.White,
                FontSize = 16,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Content = new Border
            {
                Background = Brushes.Transparent,
                Child = fallback,
            };
        }
        else
        {
            var header = new TextBlock
            {
                Text = title,
                Foreground = Brushes.White,
                FontSize = 12,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(10, 5, 10, 5),
                VerticalAlignment = VerticalAlignment.Center,
            };
            var border = new Border
            {
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(1),
                BorderBrush = new SolidColorBrush(Color.FromArgb(70, 255, 255, 255)),
                Background = Brushes.Transparent,
                Child = header,
            };
            Content = border;
        }
    }

    /// <summary>Handle de miniature (compatibilité logging — toujours IntPtr.Zero avec PrintWindow).</summary>
    public IntPtr ThumbnailHandle => IntPtr.Zero;

    /// <summary>Capture le contenu d'une fenêtre HWND en BitmapSource (PrintWindow PW_RENDERFULLCONTENT).</summary>
    public static BitmapSource? CaptureWindowBitmap(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out Rect rect)) return null;
        int width = rect.Right - rect.Left;
        int height = rect.Bottom - rect.Top;
        if (width <= 0 || height <= 0) return null;
        try
        {
            using var bitmap = new System.Drawing.Bitmap(width, height);
            using (var graphics = System.Drawing.Graphics.FromImage(bitmap))
            {
                IntPtr hdc = graphics.GetHdc();
                try { PrintWindow(hwnd, hdc, PwRenderFullContent); }
                finally { graphics.ReleaseHdc(hdc); }
            }
            var image = ToBitmapSource(bitmap);
            return image is not null && !LooksBlank(image) ? image : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Taille de carte (DIP) adaptée au ratio de la fenêtre source.
    /// Si cachedWidth/Height > 0 (fenêtre minimisée avec cache), utilise ces dimensions
    /// au lieu du rect actuel (qui est bogué pour une fenêtre minimisée).
    /// </summary>
    public static (double Width, double Height) ComputeSizeForSource(IntPtr sourceHandle, double maxWidthDip, double maxHeightDip, int cachedWidth = 0, int cachedHeight = 0)
    {
        const double horizontalMargins = 2 * MarginDip;
        const double verticalExtras = HeaderHeightDip + MarginDip;
        double innerMaxW = Math.Max(40, maxWidthDip - horizontalMargins);
        double innerMaxH = Math.Max(30, maxHeightDip - verticalExtras);

        double aspect;
        if (cachedWidth > 0 && cachedHeight > 0)
        {
            // Utiliser les dimensions en cache (fenêtre minimisée)
            aspect = (double)cachedWidth / cachedHeight;
        }
        else if (sourceHandle == IntPtr.Zero || !GetWindowRect(sourceHandle, out Rect client) ||
            client.Right <= client.Left || client.Bottom <= client.Top)
        {
            return (maxWidthDip, maxHeightDip);
        }
        else
        {
            aspect = (double)(client.Right - client.Left) / (client.Bottom - client.Top);
        }

        double thumbW, thumbH;
        if (aspect > innerMaxW / innerMaxH)
        {
            thumbW = innerMaxW;
            thumbH = thumbW / aspect;
        }
        else
        {
            thumbH = innerMaxH;
            thumbW = thumbH * aspect;
        }
        return (thumbW + horizontalMargins, thumbH + verticalExtras);
    }

    /// <summary>Positionne (DIP écran), affiche et capture la fenêtre source via PrintWindow.</summary>
    public void ShowAt(double leftDip, double topDip)
    {
        Left = leftDip;
        Top = topDip;
        if (!IsVisible) Show();
        UpdateLayout();

        try
        {
            BitmapSource? bitmap = null;
            int cachedWidth = 0, cachedHeight = 0;

            // Si la fenêtre est minimisée, aller directement au cache (PrintWindow
            // ne fonctionne pas sur une fenêtre réduite).
            bool isMinimized = IsIconic(_sourceHandle);
            if (isMinimized)
            {
                if (TryGetCachedBitmap(out var cached))
                {
                    bitmap = cached.Image;
                    cachedWidth = cached.Width;
                    cachedHeight = cached.Height;
                }
            }
            else
            {
                bitmap = CaptureSourceBitmap();
                if (bitmap is null && TryGetCachedBitmap(out var cached))
                {
                    bitmap = cached.Image;
                    cachedWidth = cached.Width;
                    cachedHeight = cached.Height;
                }
            }

            if (bitmap is not null)
            {
                // Stretch.Fill = remplit 100% de l'aperçu (scale à 100%), même si ça distord légèrement.
                // C'est le comportement demandé : l'aperçu occupe toute la place disponible.
                var image = new Image { Source = bitmap, Stretch = Stretch.Fill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                Content = new Grid { Children = { new Border { Background = Brushes.Transparent, Child = image } } };
            }
            else if (isMinimized)
            {
                FileLog.Write("taskbar", $"Aperçu fenêtre minimisée sans cache disponible : {_sourceHandle}");
            }
        }
        catch (Exception ex)
        {
            FileLog.Write("taskbar", $"Capture fenêtre aperçu échouée : {ex.Message}");
        }
    }

    private bool TryGetCachedBitmap(out (BitmapSource Image, int Width, int Height) cached)
    {
        cached = default;
        if (_sourceHandle == IntPtr.Zero) return false;
        return _visibleCache.TryGetValue(_sourceHandle, out cached);
    }

    /// <summary>Tente d'obtenir les dimensions en cache pour une fenêtre (pour calculer le ratio sans GetWindowRect bogué).</summary>
    public static bool TryGetCachedDimensions(IntPtr hwnd, out int width, out int height)
    {
        width = 0; height = 0;
        if (hwnd == IntPtr.Zero) return false;
        return _visibleCache.TryGetValue(hwnd, out var cached) && (width = cached.Width) > 0 && (height = cached.Height) > 0;
    }

    private BitmapSource? CaptureSourceBitmap()
    {
        if (_sourceHandle == IntPtr.Zero) return null;
        if (!GetWindowRect(_sourceHandle, out Rect rect)) return null;
        int width = rect.Right - rect.Left;
        int height = rect.Bottom - rect.Top;
        if (width <= 0 || height <= 0) return null;

        try
        {
            using var bitmap = new System.Drawing.Bitmap(width, height);
            using (var graphics = System.Drawing.Graphics.FromImage(bitmap))
            {
                IntPtr hdc = graphics.GetHdc();
                try
                {
                    PrintWindow(_sourceHandle, hdc, PwRenderFullContent);
                }
                finally { graphics.ReleaseHdc(hdc); }
            }

            var image = ToBitmapSource(bitmap);
            if (image is not null && !LooksBlank(image))
            {
                // Mettre en cache pour réutilisation si fenêtre réduite plus tard.
                UpdateVisibleCache(_sourceHandle, image, width, height);
                return image;
            }
            return null;
        }
        catch (Exception ex)
        {
            FileLog.Write("taskbar", $"PrintWindow aperçu échoué : {ex.Message}");
            return null;
        }
    }

    public void Dispose()
    {
        try { Close(); } catch { /* fenêtre déjà fermée */ }
    }

    protected override void OnClosed(EventArgs e) { base.OnClosed(e); }

    private static BitmapSource? ToBitmapSource(System.Drawing.Bitmap bitmap)
    {
        using var ms = new MemoryStream();
        bitmap.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
        ms.Position = 0;
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = ms;
        image.EndInit();
        image.Freeze();
        return image;
    }

    private static bool LooksBlank(BitmapSource image)
    {
        try
        {
            int width = image.PixelWidth;
            int height = image.PixelHeight;
            if (width <= 0 || height <= 0) return true;
            var pixels = new byte[width * height * 4];
            image.CopyPixels(pixels, width * 4, 0);
            int min = 255, max = 0;
            for (int i = 0; i + 2 < pixels.Length; i += 4)
            {
                int lum = (pixels[i] + pixels[i + 1] + pixels[i + 2]) / 3;
                if (lum < min) min = lum;
                if (lum > max) max = lum;
            }
            return max - min < 8;
        }
        catch { return false; }
    }

    private const uint PwRenderFullContent = 0x00000002;

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);

    [DllImport("user32.dll")]
    private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hwnd);
}
