using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using DeskSphere.Core;

namespace DeskSphere.App.Taskbar;

/// <summary>
/// Aperçu miniature d'une fenêtre au survol, rendu par DWM (DwmRegisterThumbnail) :
/// le contenu de la fenêtre source est composé en direct dans cette fenêtre sans
/// bordure, jamais activée, toujours au premier plan. Si DWM refuse l'enregistrement
/// (fenêtre fermée entre-temps, composition indisponible), la carte titre reste seule.
/// </summary>
public sealed class ThumbnailPreviewWindow : Window, IDisposable
{
    private const int HeaderHeightDip = 26;
    private const int MarginDip = 6;

    private readonly IntPtr _sourceHandle;
    private readonly bool _trayMode;
    private readonly int _traySourceLeft;
    private readonly int _traySourceTop;
    private readonly int _traySourceRight;
    private readonly int _traySourceBottom;
    private IntPtr _thumbnail = IntPtr.Zero;
    private bool _disposed;

    public ThumbnailPreviewWindow(IntPtr sourceHandle, string title, double widthDip, double heightDip)
        : this(sourceHandle, title, widthDip, heightDip, trayMode: false, 0, 0, 0, 0, "")
    {
    }

    /// <summary>Variante tray : miniature DWM d'un sous-rectangle de la fenêtre source (bouton natif), sans en-tête.</summary>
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
        // Fenêtre opaque (non layered) : DWM ne compose pas les miniatures dans une
        // fenêtre layered/transparente, l'aperçu restait vide. Le fond reprend la
        // couleur de la carte pour masquer les coins de la fenêtre sans bordure.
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
            // Repli si DWM refuse la source : glyphe approximatif du bouton tray.
            var fallback = new TextBlock
            {
                Text = fallbackGlyph.Length > 0 ? fallbackGlyph : (title.Length > 0 ? title[..1] : "?"),
                Foreground = System.Windows.Media.Brushes.White,
                FontSize = 16,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Content = new Border
            {
                Background = System.Windows.Media.Brushes.Transparent,
                Child = fallback,
            };
        }
        else
        {
            var header = new TextBlock
            {
                Text = title,
                Foreground = System.Windows.Media.Brushes.White,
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
                // Fond transparent : un fond opaque peindrait PAR-DESSUS la miniature
                // DWM (composée sous le contenu client) et la masquerait. Le fond
                // opaque de la fenêtre (même couleur) reste visible autour.
                Background = System.Windows.Media.Brushes.Transparent,
                Child = header,
            };
            Content = border;
        }
    }

    /// <summary>Positionne (DIP écran), affiche et enregistre la miniature DWM de la fenêtre source.</summary>
    public void ShowAt(double leftDip, double topDip)
    {
        Left = leftDip;
        Top = topDip;
        if (!IsVisible) Show();
        RegisterThumbnail();
        UpdateLayout();
        // Recalcule les propriétés une fois la source WPF attachée : l'échelle
        // DIP→pixels peut encore valoir 1.0 au moment de l'enregistrement,
        // ce qui tassait la miniature dans un coin (aperçu « vide » à 150 %).
        UpdateThumbnailProperties();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        UnregisterThumbnail();
        try { Close(); } catch { /* fenêtre déjà fermée */ }
    }

    protected override void OnClosed(EventArgs e)
    {
        UnregisterThumbnail();
        base.OnClosed(e);
    }

    /// <summary>Handle de miniature DWM (Zero si l'enregistrement a échoué) — diagnostic.</summary>
    public IntPtr ThumbnailHandle => _thumbnail;

    /// <summary>
    /// Taille de carte (DIP) adaptée au ratio de la fenêtre source : la miniature
    /// DWM est étirée dans le RectDestination, une carte 280×190 forcée sur une
    /// fenêtre plein écran 16:9 déformait Chrome (texte écrasé). On fait tenir la
    /// zone miniature (carte moins marges/en-tête) dans le ratio source.
    /// </summary>
    public static (double Width, double Height) ComputeSizeForSource(IntPtr sourceHandle, double maxWidthDip, double maxHeightDip)
    {
        const double horizontalMargins = 2 * MarginDip;
        const double verticalExtras = HeaderHeightDip + MarginDip;
        double innerMaxW = Math.Max(40, maxWidthDip - horizontalMargins);
        double innerMaxH = Math.Max(30, maxHeightDip - verticalExtras);

        if (sourceHandle == IntPtr.Zero || !GetClientRect(sourceHandle, out RectI client) ||
            client.Right <= client.Left || client.Bottom <= client.Top)
        {
            return (maxWidthDip, maxHeightDip);
        }

        double aspect = (double)(client.Right - client.Left) / (client.Bottom - client.Top);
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

    private void RegisterThumbnail()
    {
        if (_thumbnail != IntPtr.Zero || _sourceHandle == IntPtr.Zero) return;
        IntPtr destHandle = new WindowInteropHelper(this).Handle;
        if (destHandle == IntPtr.Zero) return;
        int hr = DwmRegisterThumbnail(destHandle, _sourceHandle, out _thumbnail);
        if (hr != 0)
        {
            _thumbnail = IntPtr.Zero;
            FileLog.Write("taskbar", $"DwmRegisterThumbnail (source={_sourceHandle}) échoué : 0x{hr:X8}");
            return;
        }
        UpdateThumbnailProperties();
        FileLog.Write("taskbar", $"Miniature DWM source={_sourceHandle} dest={destHandle} OK");
    }

    private void UnregisterThumbnail()
    {
        if (_thumbnail == IntPtr.Zero) return;
        try { DwmUnregisterThumbnail(_thumbnail); } catch { /* miniature déjà détruite par DWM */ }
        _thumbnail = IntPtr.Zero;
    }

    private void UpdateThumbnailProperties()
    {
        if (_thumbnail == IntPtr.Zero) return;
        double scale = GetScale();
        int destWidth = Math.Max(1, (int)Math.Round(Width * scale));
        int destHeight = Math.Max(1, (int)Math.Round(Height * scale));
        int margin = (int)Math.Round(MarginDip * scale);
        int header = (int)Math.Round(HeaderHeightDip * scale);
        var props = _trayMode
            ? new DwmThumbnailProperties
            {
                Flags = DwmTnpRectDestination | DwmTnpRectSource | DwmTnpOpacity | DwmTnpVisible,
                RectDestination = new RectI(1, 1, Math.Max(1, destWidth - 2), Math.Max(1, destHeight - 2)),
                RectSource = new RectI(_traySourceLeft, _traySourceTop, Math.Max(1, _traySourceRight - _traySourceLeft), Math.Max(1, _traySourceBottom - _traySourceTop)),
                Opacity = 255,
                Visible = true,
                SourceHtmlContents = false,
            }
            : new DwmThumbnailProperties
            {
                Flags = DwmTnpRectDestination | DwmTnpRectSource | DwmTnpOpacity | DwmTnpVisible,
                RectDestination = new RectI(margin, header, Math.Max(1, destWidth - (2 * margin)), Math.Max(1, destHeight - header - margin)),
                // Rectangle client explicite de la source : un rcSource vide (0,0,0,0)
                // produit une miniature vide malgré un enregistrement réussi.
                RectSource = SourceClientRect(),
                Opacity = 255,
                Visible = true,
                SourceHtmlContents = false,
            };
        int hr = DwmUpdateThumbnailProperties(_thumbnail, ref props);
        if (hr != 0)
            FileLog.Write("taskbar", $"DwmUpdateThumbnailProperties échoué : 0x{hr:X8}");
    }

    private RectI SourceClientRect()
    {
        if (_sourceHandle != IntPtr.Zero && GetClientRect(_sourceHandle, out RectI client) &&
            client.Right > client.Left && client.Bottom > client.Top)
        {
            return new RectI(0, 0, client.Right - client.Left, client.Bottom - client.Top);
        }
        return new RectI(0, 0, 1, 1);
    }

    private double GetScale()
    {
        var source = PresentationSource.FromVisual(this);
        return source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
    }

    private const uint DwmTnpRectDestination = 0x00000001;
    private const uint DwmTnpRectSource = 0x00000002;
    private const uint DwmTnpOpacity = 0x00000004;
    private const uint DwmTnpVisible = 0x00000008;

    [StructLayout(LayoutKind.Sequential)]
    private struct RectI
    {
        public RectI(int x, int y, int width, int height)
        {
            Left = x;
            Top = y;
            Right = x + width;
            Bottom = y + height;
        }

        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DwmThumbnailProperties
    {
        public uint Flags;
        public RectI RectDestination;
        public RectI RectSource;
        public byte Opacity;
        [MarshalAs(UnmanagedType.Bool)]
        public bool Visible;
        [MarshalAs(UnmanagedType.Bool)]
        public bool SourceHtmlContents;
    }

    [DllImport("user32.dll")]
    private static extern bool GetClientRect(IntPtr hwnd, out RectI rect);

    [DllImport("dwmapi.dll")]
    private static extern int DwmRegisterThumbnail(IntPtr destination, IntPtr source, out IntPtr thumbnail);

    [DllImport("dwmapi.dll")]
    private static extern int DwmUnregisterThumbnail(IntPtr thumbnail);

    [DllImport("dwmapi.dll")]
    private static extern int DwmUpdateThumbnailProperties(IntPtr thumbnail, ref DwmThumbnailProperties properties);
}
