using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DeskSphere.App.Taskbar;

/// <summary>
/// Comparaison d'icônes tray par leur rendu : permet d'associer un bouton UIA
/// (souvent sans nom d'affichage ou localisé) à l'exécutable correspondant dans
/// le registre, via la comparaison du PNG <c>IconSnapshot</c> avec l'icône
/// capturée. Seuls les pixels opaques du snapshot sont comparés, ce qui ignore
/// le fond de la bulle et le padding du bouton.
/// </summary>
internal static class TrayIconMatcher
{
    private static readonly double[] Fractions = { 0.20, 0.30, 0.40, 0.50, 0.60, 0.70, 0.80, 0.90, 1.00 };

    /// <summary>Score de similarité (0 = identique, au-delà de ~24 = différentes).</summary>
    public static double Score(BitmapSource? candidate, BitmapSource? snapshot)
    {
        if (candidate is null || snapshot is null) return double.MaxValue;
        int width = candidate.PixelWidth;
        int height = candidate.PixelHeight;
        if (width < 4 || height < 4) return double.MaxValue;

        byte[]? candidatePixels = ToPbgra32(candidate);
        if (candidatePixels is null) return double.MaxValue;

double best = double.MaxValue;
        foreach (double fraction in Fractions)
        {
            byte[]? scaled = RenderScaled(snapshot, width, height, fraction);
            if (scaled is null) continue;

            double value = Compare(candidatePixels, scaled);
            if (value < best) best = value;
            if (best <= 10) break;
        }
        return best;
    }

    private static byte[]? ToPbgra32(BitmapSource source)
    {
        try
        {
            var converted = new FormatConvertedBitmap(source, PixelFormats.Pbgra32, null, 0);
            int stride = converted.PixelWidth * 4;
            var buffer = new byte[converted.PixelHeight * stride];
            converted.CopyPixels(buffer, stride, 0);
            return buffer;
        }
        catch
        {
            return null;
        }
    }

private static byte[]? RenderScaled(BitmapSource snapshot, int width, int height, double fraction)
    {
        try
        {
            double drawWidth = width * fraction;
            double drawHeight = drawWidth * snapshot.PixelHeight / (double)Math.Max(1, snapshot.PixelWidth);
            if (drawWidth <= 0 || drawHeight <= 0) return null;

            var visual = new DrawingVisual();
            using (var context = visual.RenderOpen())
            {
                context.DrawImage(snapshot, new Rect(
                    (width - drawWidth) / 2.0,
                    (height - drawHeight) / 2.0,
                    drawWidth,
                    drawHeight));
            }

            var target = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            target.Render(visual);

            int stride = width * 4;
            var buffer = new byte[height * stride];
            target.CopyPixels(buffer, stride, 0);
            return buffer;
        }
        catch
        {
            return null;
        }
    }

    private static double Compare(byte[] candidate, byte[] snapshot)
    {
        double sum = 0;
        int count = 0;

        for (int i = 0; i < candidate.Length; i += 4)
        {
            if (snapshot[i + 3] < 128) continue;
            if (candidate[i + 3] < 32) continue;

            double candidateLuminance = 0.299 * candidate[i] + 0.587 * candidate[i + 1] + 0.114 * candidate[i + 2];
            double snapshotLuminance = 0.299 * snapshot[i] + 0.587 * snapshot[i + 1] + 0.114 * snapshot[i + 2];
            sum += Math.Abs(candidateLuminance - snapshotLuminance);
            count++;
        }

        if (count < 24) return double.MaxValue;
        return sum / (double)count;
    }
}
