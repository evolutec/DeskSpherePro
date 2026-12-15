namespace DeskSphere.Core.Taskbar;

/// <summary>Rectangle en pixels physiques (coordonnées écran Win32 : Left/Top/Right/Bottom, Right/Bottom exclusifs).</summary>
public readonly record struct PixelRect(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;
}

/// <summary>
/// Géométrie pure de la barre des tâches custom : rectangle de la barre sur un
/// moniteur, zone de travail rognée en conséquence, rayon de coin selon la forme.
/// Aucun appel Win32 ici — testable unitairement, l'hôte WPF convertit DIP/pixels.
/// </summary>
public static class TaskbarGeometry
{
    public static bool IsHorizontal(TaskbarPosition position) =>
        position is TaskbarPosition.Bottom or TaskbarPosition.Top;

    /// <summary>Rectangle de la barre collée au bord choisi du moniteur, sur toute sa longueur.</summary>
    public static PixelRect ComputeBarRect(PixelRect monitor, TaskbarPosition position, int thicknessPx)
    {
        return ComputeBarRect(monitor, position, thicknessPx, 100);
    }

    /// <summary>Rectangle de la barre avec longueur configurable (% de l'écran), centrée.</summary>
    public static PixelRect ComputeBarRect(PixelRect monitor, TaskbarPosition position, int thicknessPx, int lengthPercent)
    {
        int t = Math.Max(1, thicknessPx);
        int pct = Math.Clamp(lengthPercent, 1, 100);
        if (IsHorizontal(position))
        {
            int width = Math.Max(1, (monitor.Width * pct) / 100);
            int left = monitor.Left + ((monitor.Width - width) / 2);
            return position switch
            {
                TaskbarPosition.Bottom => new PixelRect(left, monitor.Bottom - t, left + width, monitor.Bottom),
                TaskbarPosition.Top => new PixelRect(left, monitor.Top, left + width, monitor.Top + t),
                _ => throw new ArgumentOutOfRangeException(nameof(position), position, null),
            };
        }
        else
        {
            int height = Math.Max(1, (monitor.Height * pct) / 100);
            int top = monitor.Top + ((monitor.Height - height) / 2);
            return position switch
            {
                TaskbarPosition.Left => new PixelRect(monitor.Left, top, monitor.Left + t, top + height),
                TaskbarPosition.Right => new PixelRect(monitor.Right - t, top, monitor.Right, top + height),
                _ => throw new ArgumentOutOfRangeException(nameof(position), position, null),
            };
        }
    }

    /// <summary>
    /// Zone de travail réservée par la barre custom, calculée depuis le moniteur
    /// COMPLET (pas depuis l'ancienne work area, qui inclut déjà la barre native :
    /// la rogner une seconde fois créait un double retrait, et ne couvrait de toute
    /// façon que l'écran principal via SPI_SETWORKAREA). Utilisée pour
    /// l'enregistrement AppBar (SHAppBarMessage ABM_SETPOS), valable par moniteur.
    /// </summary>
    public static PixelRect ComputeWorkArea(PixelRect monitor, TaskbarPosition position, int thicknessPx) =>
        ShrinkWorkArea(monitor, position, thicknessPx);

    /// <summary>
    /// Zone de travail (WorkArea) rognée de l'épaisseur de la barre sur le bord choisi :
    /// les fenêtres maximisées ne passent plus sous la barre custom.
    /// </summary>
    public static PixelRect ShrinkWorkArea(PixelRect workArea, TaskbarPosition position, int thicknessPx)
    {
        int t = Math.Max(1, thicknessPx);
        return position switch
        {
            TaskbarPosition.Bottom => workArea with { Bottom = workArea.Bottom - t },
            TaskbarPosition.Top => workArea with { Top = workArea.Top + t },
            TaskbarPosition.Left => workArea with { Left = workArea.Left + t },
            TaskbarPosition.Right => workArea with { Right = workArea.Right - t },
            _ => throw new ArgumentOutOfRangeException(nameof(position), position, null),
        };
    }

    /// <summary>
    /// Rectangle de la barre en mode masqué (auto-hide) : décalé vers l'extérieur du
    /// bord de sorte qu'il ne reste qu'une fine bande visible (<paramref name="visibleStripPx"/>),
    /// sur laquelle le curseur peut revenir pour rappeler la barre.
    /// </summary>
    public static PixelRect ComputeHiddenBarRect(PixelRect monitor, TaskbarPosition position, int thicknessPx, int visibleStripPx = 2)
    {
        return ComputeHiddenBarRect(monitor, position, thicknessPx, 100, visibleStripPx);
    }

    /// <summary>Version avec longueur configurable : la bande masquée suit la même longueur que la barre affichée.</summary>
    public static PixelRect ComputeHiddenBarRect(PixelRect monitor, TaskbarPosition position, int thicknessPx, int lengthPercent, int visibleStripPx = 2)
    {
        int t = Math.Max(1, thicknessPx);
        int strip = Math.Clamp(visibleStripPx, 1, t);
        var bar = ComputeBarRect(monitor, position, t, lengthPercent);
        return position switch
        {
            TaskbarPosition.Bottom => bar with { Top = bar.Top + (t - strip), Bottom = bar.Bottom + (t - strip) },
            TaskbarPosition.Top => bar with { Top = bar.Top - (t - strip), Bottom = bar.Bottom - (t - strip) },
            TaskbarPosition.Left => bar with { Left = bar.Left - (t - strip), Right = bar.Right - (t - strip) },
            TaskbarPosition.Right => bar with { Left = bar.Left + (t - strip), Right = bar.Right + (t - strip) },
            _ => bar,
        };
    }

    /// <summary>Le point (curseur, en pixels écran) est-il collé au bord ancré du moniteur (à <paramref name="tolerancePx"/> près) ?</summary>
    public static bool IsPointAtEdge(PixelRect monitor, TaskbarPosition position, int x, int y, int tolerancePx = 2)
    {
        int tol = Math.Max(0, tolerancePx);
        return position switch
        {
            TaskbarPosition.Bottom => y >= monitor.Bottom - 1 - tol && y < monitor.Bottom && x >= monitor.Left && x < monitor.Right,
            TaskbarPosition.Top => y >= monitor.Top && y <= monitor.Top + tol && x >= monitor.Left && x < monitor.Right,
            TaskbarPosition.Left => x >= monitor.Left && x <= monitor.Left + tol && y >= monitor.Top && y < monitor.Bottom,
            TaskbarPosition.Right => x >= monitor.Right - 1 - tol && x < monitor.Right && y >= monitor.Top && y < monitor.Bottom,
            _ => false,
        };
    }

    /// <summary>Rayon de coin (en DIP) du panneau selon la forme. Pilule = moitié de l'épaisseur.</summary>
    public static double GetCornerRadiusDip(TaskbarShape shape, double thicknessDip) => shape switch
    {
        TaskbarShape.Win11 => 0,
        TaskbarShape.Classic => 6,
        TaskbarShape.Dock => 20,
        TaskbarShape.Dock2 => 20,
        TaskbarShape.Dock3 => 20,
        TaskbarShape.Pill => Math.Max(0, thicknessDip) / 2.0,
        // Parallélépipède : dessin canvas en polygones, pas de coins arrondis.
        TaskbarShape.Parallelepiped => 0,
        _ => throw new ArgumentOutOfRangeException(nameof(shape), shape, null),
    };

    /// <summary>
    /// Nombre de panneaux dessinés côte à côte pour la forme (1 = barre unique).
    /// Dock2/Dock3 partagent la même fenêtre : segments séparés par des espaces
    /// dans le panneau d'icônes, fond multi-panneaux dessiné par canvas, et une
    /// seule horloge en fin de barre.
    /// </summary>
    public static int GetSegmentCount(TaskbarShape shape) => shape switch
    {
        TaskbarShape.Dock2 => 2,
        TaskbarShape.Dock3 => 3,
        _ => 1,
    };

    /// <summary>True si la forme dessine son fond sur le canvas dédié (parallélépipède, multi-docks) au lieu du Border classique.</summary>
    public static bool UsesCanvasBackground(TaskbarShape shape) =>
        shape is TaskbarShape.Parallelepiped or TaskbarShape.Dock2 or TaskbarShape.Dock3;
}
