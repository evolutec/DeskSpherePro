using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media.Imaging;
using DeskSphere.Core;
using DeskSphere.Core.Taskbar;

namespace DeskSphere.App.Taskbar;

/// <summary>
/// Capture des icônes tray natives pour les afficher DANS la barre DeskSphere
/// (vrais contrôles WPF, plus de fenêtres miniatures superposées) : rendu hors
/// écran de Shell_TrayWnd via PrintWindow(PW_RENDERFULLCONTENT), puis rognage
/// au rectangle physique du bouton. Si la surface XAML ne se rend pas ainsi
/// (bitmap noir uniforme), l'appelant retombe sur un glyphe textuel.
/// </summary>
public static class TrayIconCapture
{
    private const uint PwRenderFullContent = 0x00000002;

    /// <summary>Rend la fenêtre tray complète en BitmapSource gelée, ou null si le rendu est vide/noir.</summary>
    public static BitmapSource? CaptureTrayWindow(IntPtr trayWindow)
    {
        if (trayWindow == IntPtr.Zero) return null;
        if (!GetWindowRect(trayWindow, out Rect rect)) return null;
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
                    if (!PrintWindow(trayWindow, hdc, PwRenderFullContent)) return null;
                }
                finally { graphics.ReleaseHdc(hdc); }
            }

            var image = ToBitmapSource(bitmap);
            return image is not null && !LooksBlank(image) ? image : null;
        }
        catch (Exception ex)
        {
            FileLog.Write("taskbar", $"Capture tray PrintWindow échouée : {ex.Message}");
            return null;
        }
    }

/// <summary>
/// Rogne une capture d'écran (coordonnées physiques écran) au rectangle d'un
/// bouton tray. Utilisé pour les icônes de débordement quand PrintWindow sur
/// la fenêtre XAML renvoie une surface vide.
/// </summary>
public static BitmapSource? CropFromScreen(BitmapSource screen, PixelRect physicalRect)
{
    if (screen is null) return null;
    int x = Math.Clamp(physicalRect.Left, 0, Math.Max(0, screen.PixelWidth - 1));
    int y = Math.Clamp(physicalRect.Top, 0, Math.Max(0, screen.PixelHeight - 1));
    int w = Math.Clamp(physicalRect.Width, 1, screen.PixelWidth - x);
    int h = Math.Clamp(physicalRect.Height, 1, screen.PixelHeight - y);
    if (w <= 0 || h <= 0) return null;
    try
    {
        var cropped = new CroppedBitmap(screen, new Int32Rect(x, y, w, h));
        return CenterSquare(cropped);
    }
    catch { return null; }
}

/// <summary>Rogne le bitmap tray complet au rectangle physique du bouton (coordonnées écran).</summary>
public static BitmapSource? Crop(BitmapSource trayBitmap, PixelRect physicalRect, IntPtr trayWindow)
    {
        if (!GetWindowRect(trayWindow, out Rect tray)) return null;
        int x = Math.Clamp(physicalRect.Left - tray.Left, 0, Math.Max(0, trayBitmap.PixelWidth - 1));
        int y = Math.Clamp(physicalRect.Top - tray.Top, 0, Math.Max(0, trayBitmap.PixelHeight - 1));
        int w = Math.Clamp(physicalRect.Width, 1, trayBitmap.PixelWidth - x);
        int h = Math.Clamp(physicalRect.Height, 1, trayBitmap.PixelHeight - y);
        if (w <= 0 || h <= 0) return null;
        try
        {
            var cropped = new CroppedBitmap(trayBitmap, new Int32Rect(x, y, w, h));
            return CenterSquare(cropped);
        }
        catch { return null; }
    }

    /// <summary>
    /// Capture une zone écran en pixels physiques (BitBlt). Utilisé pour figer
    /// le rendu d'une miniature DWM transitoire du bouton tray natif : PrintWindow
    /// rend une image noire sur la surface XAML de Windows 11, alors que la
    /// miniature DWM compose correctement — on la photographie puis on la ferme.
    /// </summary>
    public static BitmapSource? CaptureScreenRect(int xPx, int yPx, int widthPx, int heightPx)
    {
        if (widthPx <= 0 || heightPx <= 0) return null;
        try
        {
            using var bitmap = new System.Drawing.Bitmap(widthPx, heightPx);
            using (var graphics = System.Drawing.Graphics.FromImage(bitmap))
            {
                graphics.CopyFromScreen(xPx, yPx, 0, 0, new System.Drawing.Size(widthPx, heightPx));
            }
            var image = ToBitmapSource(bitmap);
            return image is not null && !LooksBlank(image) ? image : null;
        }
        catch (Exception ex)
        {
            FileLog.Write("taskbar", $"Capture écran tray échouée : {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Rogne au carré centré : le rectangle d'un bouton tray natif fait environ
    /// 48×72 px pour un glyphe centré ~24×24 — sans rognage, l'icône affichée
    /// dans la barre serait minuscule.
    /// </summary>
    public static BitmapSource? CenterSquare(BitmapSource source)
    {
        int side = Math.Min(source.PixelWidth, source.PixelHeight);
        if (side <= 0 || (source.PixelWidth == side && source.PixelHeight == side)) return source;
        int ox = (source.PixelWidth - side) / 2;
        int oy = (source.PixelHeight - side) / 2;
        var cropped = new CroppedBitmap(source, new Int32Rect(ox, oy, side, side));
        cropped.Freeze();
        return cropped;
    }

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

    /// <summary>Bitmap noir uniforme (surface non rendue par PrintWindow) : plage de luminance quasi nulle.</summary>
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
}
