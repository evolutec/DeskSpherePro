using System.Text.Json;
using System.Text.Json.Serialization;

namespace DeskSphere.Core.Taskbar;

/// <summary>Bord de l'écran où la barre des tâches DeskSphere est ancrée.</summary>
public enum TaskbarPosition
{
    Bottom,
    Top,
    Left,
    Right,
}

/// <summary>Forme visuelle de la barre des tâches DeskSphere.</summary>
public enum TaskbarShape
{
    Win11,
    Dock,
    Pill,
    Classic,
    /// <summary>Dalle en parallélépipède : face avant inclinée, dessus éclairé, côtés assombris (fond dessiné par canvas).</summary>
    Parallelepiped,
    /// <summary>Deux docks flottants côte à côte (fond dessiné par canvas, une seule horloge en fin de barre).</summary>
    Dock2,
    /// <summary>Trois docks flottants côte à côte (fond dessiné par canvas, une seule horloge en fin de barre).</summary>
    Dock3,
}

/// <summary>Alignement horizontal (ou vertical sur les bords gauche/droit) du groupe d'icônes.</summary>
public enum TaskbarAlignment
{
    Left,
    Center,
    /// <summary>Placement libre : chaque icône garde une position absolue (décalages persistés, glisser-déposer sans réordonnancement).</summary>
    Custom,
}

/// <summary>
/// Position libre d'une icône en alignement <see cref="TaskbarAlignment.Custom"/> :
/// position ABSOLUE dans le conteneur de la barre — X le long de la barre depuis
/// son début (0 = coin de départ : une icône seule à gauche est donc possible),
/// Y décalage dans l'épaisseur par rapport à la position centrée. Chaque icône
/// se place où on la dépose, indépendamment des autres (aucun flux).
/// </summary>
public sealed class IconPlacement
{
    /// <summary>Jeton d'icône (même format que <see cref="TaskbarSettings.IconOrder"/>).</summary>
    public string Token { get; set; } = "";
    /// <summary>Position le long de l'axe de la barre depuis son début, en DIP (0 = bord de départ).</summary>
    public double X { get; set; }
    /// <summary>Décalage dans l'épaisseur de la barre par rapport au centrage, en DIP (positif = vers le bas).</summary>
    public double Y { get; set; }
}

/// <summary>
/// Visibilité de la barre des tâches native Windows 11 pendant que la barre
/// DeskSphere est active (inspiré des mods Windhawk « disable taskbar » et
/// « auto-hide when maximized » — réimplémenté, aucun code repris) :
/// Visible = barre native inchangée ; Hidden = jamais affichée ;
/// HiddenWhenMaximized = cachée dès qu'une fenêtre est maximisée sur le moniteur.
/// </summary>
public enum NativeTaskbarVisibility
{
    Visible,
    Hidden,
    HiddenWhenMaximized,
}

/// <summary>Mode d'affichage du panneau paramètres rapides dans la zone de notification.</summary>
public enum QuickSettingsMode
{
    /// <summary>Un seul cercle regroupant tous les contrôles rapides.</summary>
    Circle,
    /// <summary>Cartes séparées (réseau, son, batterie) affichées côte à côte.</summary>
    Cards,
}

/// <summary>Mode d'affichage des icônes de la zone de notification.</summary>
public enum HiddenIconsMode
{
    /// <summary>Afficher la zone « icônes cachées » (flèche upward) avec les icônes secondaires dedans.</summary>
    ShowHiddenArea,
    /// <summary>Monter toutes les icônes alignées directement dans la zone de notification.</summary>
    ShowAllIcons,
}

/// <summary>Application épinglée à la barre DeskSphere (phase 3, sans aucun script tiers).</summary>
public sealed class PinnedTaskbarApp
{
    public string Path { get; set; } = "";
    public string? TargetPath { get; set; }
    public string DisplayName { get; set; } = "";

    public string EffectiveTargetPath => !string.IsNullOrWhiteSpace(TargetPath) ? TargetPath : Path;
}

/// <summary>
/// Réglages de la barre des tâches custom DeskSphere (phases 2-3), persistés en JSON
/// sous %LOCALAPPDATA%\DeskSphere\Taskbar\settings.json. La barre est opt-in :
/// par défaut désactivée, la barre Windows native reste seule affichée.
/// Chaque profil de bureau possède SA barre : settings-{slug}.json chargé à
/// l'activation du profil (cloné des réglages globaux à la première activation,
/// puis indépendant — comme les icônes et le fond d'écran du profil).
/// </summary>
public sealed class TaskbarSettings
{
    public bool Enabled { get; set; }
    /// <summary>Masquage automatique : la barre coulisse hors écran, revenir au bord la rappelle (phase 3).</summary>
    public bool AutoHide { get; set; }
    /// <summary>Barre native Windows 11 pendant que la barre DeskSphere est active (défaut Visible = inchangée).</summary>
    public NativeTaskbarVisibility NativeTaskbar { get; set; } = NativeTaskbarVisibility.Visible;
    /// <summary>Applications épinglées à la barre DeskSphere, dans l'ordre d'affichage.</summary>
    public List<PinnedTaskbarApp> PinnedApps { get; set; } = new();
    /// <summary>Alignement du groupe épinglés + fenêtres ouvertes (phase 4).</summary>
    public TaskbarAlignment Alignment { get; set; } = TaskbarAlignment.Left;
    /// <summary>Bouton Windows (menu Démarrer natif) visible dans la barre (désactivable).</summary>
    public bool ShowWindowsButton { get; set; } = true;
    /// <summary>Ordre persistant des icônes de la barre (glisser-déposer) : jetons « sys:windows », « sys:desksphere », « sys:taskview », « pin:&lt;chemin normalisé&gt; », « run:&lt;exe&gt;|&lt;titre&gt; ». Vide = ordre par défaut.</summary>
    public List<string> IconOrder { get; set; } = new();
    /// <summary>Positions libres des icônes (alignement Custom uniquement) : décalages DIP par jeton. Vide = flux classique.</summary>
    public List<IconPlacement> IconPlacements { get; set; } = new();
    /// <summary>Bouton Affichage des tâches (bureaux virtuels) visible en tête de barre (phase 4, désactivable).</summary>
    public bool ShowTaskViewButton { get; set; } = true;
    /// <summary>Barre affichée sur tous les moniteurs (phase 4) ; sinon écran principal uniquement.</summary>
    public bool ShowOnAllMonitors { get; set; } = true;
    /// <summary>Afficher la date dans la zone de notification (horloge).</summary>
    public bool ShowDate { get; set; } = true;
    /// <summary>Afficher l'heure dans la zone de notification (horloge).</summary>
    public bool ShowTime { get; set; } = true;
    /// <summary>Mode d'affichage du panneau paramètres rapides (cercle unique ou cartes séparées).</summary>
    public QuickSettingsMode QuickSettingsMode { get; set; } = QuickSettingsMode.Circle;
    /// <summary>Le cercle Quick Settings s'affiche sur tous les moniteurs ; sinon écran principal uniquement.</summary>
    public bool QuickSettingsShowOnAllMonitors { get; set; } = true;
    /// <summary>Mode d'affichage des icônes de la zone de notification (zone cachées ou toutes alignées).</summary>
    public HiddenIconsMode HiddenIconsMode { get; set; } = HiddenIconsMode.ShowHiddenArea;
    public TaskbarPosition Position { get; set; } = TaskbarPosition.Bottom;
    public TaskbarShape Shape { get; set; } = TaskbarShape.Win11;
    /// <summary>Opacité du fond de la barre, en pourcentage (0–100).</summary>
    public int OpacityPercent { get; set; } = 85;
    /// <summary>Couleur de fond au format « #RRGGBB » (l'opacité est appliquée séparément).</summary>
    public string ColorHex { get; set; } = "#232733";
    /// <summary>
    /// Épaisseur interne de la barre en DIP : taille des icônes et proportions du
    /// dock (rayon pilule, bandes). N'augmente PAS la hauteur occupée sur l'écran
    /// (voir <see cref="HeightDip"/>) — les icônes sont bornées par cette hauteur.
    /// </summary>
    public double ThicknessDip { get; set; } = 56;
    /// <summary>
    /// Hauteur occupée sur l'écran en DIP (fenêtre + zone de travail réservée).
    /// Indépendante de <see cref="ThicknessDip"/> : augmenter l'épaisseur ne rend
    /// plus la barre plus haute à l'écran. 0 ou absent (anciens fichiers) =
    /// hérité de <see cref="ThicknessDip"/> (comportement historique).
    /// </summary>
    public double HeightDip { get; set; }
    /// <summary>Hauteur écran effective (repli sur l'épaisseur pour les anciens fichiers).</summary>
    [JsonIgnore]
    public double EffectiveHeightDip => HeightDip > 0 ? HeightDip : ThicknessDip;
    /// <summary>Longueur de la barre en pourcentage de l'écran (0-100%). 100 = pleine taille.</summary>
    public int LengthPercent { get; set; } = 100;
    /// <summary>Espacement entre les icônes en mode placement libre (Custom), en DIP.</summary>
    public double IconSpacingDip { get; set; } = 8;

    /// <summary>Nom du profil associé (optionnel). Si vide, utilise les paramètres globaux.</summary>
    public string? ProfileSlug { get; set; }

    public static TaskbarSettings Default() => new();

    /// <summary>Crée une copie profonde de ces réglages.</summary>
    public TaskbarSettings Clone()
    {
        var clone = new TaskbarSettings
        {
            Enabled = Enabled,
            AutoHide = AutoHide,
            NativeTaskbar = NativeTaskbar,
            Alignment = Alignment,
            ShowWindowsButton = ShowWindowsButton,
            Position = Position,
            Shape = Shape,
            OpacityPercent = OpacityPercent,
            ColorHex = ColorHex,
            ThicknessDip = ThicknessDip,
            HeightDip = HeightDip,
            LengthPercent = LengthPercent,
            IconSpacingDip = IconSpacingDip,
            ShowDate = ShowDate,
            ShowTime = ShowTime,
            QuickSettingsMode = QuickSettingsMode,
            QuickSettingsShowOnAllMonitors = QuickSettingsShowOnAllMonitors,
            HiddenIconsMode = HiddenIconsMode,
            ProfileSlug = ProfileSlug,
        };
        clone.PinnedApps = new List<PinnedTaskbarApp>(PinnedApps.Select(p => new PinnedTaskbarApp
        {
            Path = p.Path,
            TargetPath = p.TargetPath,
            DisplayName = p.DisplayName,
        }));
        clone.IconOrder = new List<string>(IconOrder);
        clone.IconPlacements = new List<IconPlacement>(IconPlacements.Select(ip => new IconPlacement
        {
            Token = ip.Token,
            X = ip.X,
            Y = ip.Y,
        }));
        return clone;
    }

    /// <summary>Copie toutes les valeurs de <paramref name="source"/> vers cette instance (copie profonde des listes).</summary>
    public void CopyFrom(TaskbarSettings source)
    {
        if (source is null) return;
        Enabled = source.Enabled;
        AutoHide = source.AutoHide;
        NativeTaskbar = source.NativeTaskbar;
        Alignment = source.Alignment;
        ShowWindowsButton = source.ShowWindowsButton;
        Position = source.Position;
        Shape = source.Shape;
        OpacityPercent = source.OpacityPercent;
        ColorHex = source.ColorHex;
        ThicknessDip = source.ThicknessDip;
        HeightDip = source.HeightDip;
        LengthPercent = source.LengthPercent;
        IconSpacingDip = source.IconSpacingDip;
        ShowDate = source.ShowDate;
        ShowTime = source.ShowTime;
        QuickSettingsMode = source.QuickSettingsMode;
        QuickSettingsShowOnAllMonitors = source.QuickSettingsShowOnAllMonitors;
        HiddenIconsMode = source.HiddenIconsMode;
        ProfileSlug = source.ProfileSlug;

        PinnedApps = new List<PinnedTaskbarApp>(source.PinnedApps.Select(p => new PinnedTaskbarApp
        {
            Path = p.Path,
            TargetPath = p.TargetPath,
            DisplayName = p.DisplayName,
        }));
        IconOrder = new List<string>(source.IconOrder);
        IconPlacements = new List<IconPlacement>(source.IconPlacements.Select(ip => new IconPlacement
        {
            Token = ip.Token,
            X = ip.X,
            Y = ip.Y,
        }));
    }
}

/// <summary>Lecture/écriture JSON des <see cref="TaskbarSettings"/> (écriture via fichier temporaire + remplacement).</summary>
public static class TaskbarSettingsStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>Chemin par défaut des paramètres de la barre des tâches (global).</summary>
    public static string DefaultPath => Path.Combine(DeskPaths.Root, "Taskbar", "settings.json");

    /// <summary>Chemin des paramètres de la barre des tâches pour un profil donné.</summary>
    /// <param name="profileSlug">Slug du profil (ex. "travail", "perso"). Si null, utilise le chemin par défaut (global).</param>
    public static string GetPathForProfile(string? profileSlug = null)
    {
        if (string.IsNullOrWhiteSpace(profileSlug))
            return DefaultPath;
        // Stocke par profil : ...\DeskSphere\Taskbar\settings-{slug}.json
        // (le dossier de DefaultPath EST déjà « Taskbar » : ne pas le redoubler).
        return Path.Combine(Path.GetDirectoryName(DefaultPath)!, $"settings-{profileSlug}.json");
    }

    public static TaskbarSettings Load(string? path = null, string? profileSlug = null)
    {
        string file = path ?? GetPathForProfile(profileSlug);
        try
        {
            if (!File.Exists(file)) return TaskbarSettings.Default();
            var settings = JsonSerializer.Deserialize<TaskbarSettings>(File.ReadAllText(file), Options);
            if (settings is null) return TaskbarSettings.Default();
            settings.PinnedApps ??= new List<PinnedTaskbarApp>();
            settings.PinnedApps.RemoveAll(p => p is null || string.IsNullOrWhiteSpace(p.Path));
            if (settings.LengthPercent <= 0 || settings.LengthPercent > 100)
                settings.LengthPercent = 100;
            settings.IconOrder ??= new List<string>();
            // Anciens fichiers sans hauteur séparée : la hauteur écran hérite de l'épaisseur.
            if (settings.HeightDip <= 0) settings.HeightDip = settings.ThicknessDip;
            settings.IconPlacements ??= new List<IconPlacement>();
            settings.IconPlacements.RemoveAll(p => p is null || string.IsNullOrWhiteSpace(p.Token));
            // S'assurer que ProfileSlug est défini
            if (!string.IsNullOrWhiteSpace(profileSlug))
                settings.ProfileSlug = profileSlug;
            return settings;
        }
        catch
        {
            // Fichier corrompu ou illisible : repartir des défauts plutôt que bloquer le démarrage.
            return TaskbarSettings.Default();
        }
    }

    public static void Save(TaskbarSettings settings, string? path = null)
    {
        if (settings.HeightDip <= 0) settings.HeightDip = settings.ThicknessDip;
        string file = path ?? GetPathForProfile(settings.ProfileSlug);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        string tmp = file + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(settings, Options));
        File.Move(tmp, file, overwrite: true);
    }
}

/// <summary>Réglages des bannières de notification DeskSphere.</summary>
public sealed class NotificationSettings
{
    public bool Enabled { get; set; } = true;
    public bool Sound { get; set; } = true;
    public bool Banners { get; set; } = true;
    public NotificationPosition Position { get; set; } = NotificationPosition.BottomRight;
    public int MaxSimultaneous { get; set; } = 5;
    public int DurationSeconds { get; set; } = 10;
    public int OpacityPercent { get; set; } = 85;
    public NotificationAnimation Animation { get; set; } = NotificationAnimation.Slide;

    public static NotificationSettings Default() => new();
}

/// <summary>Bord/coin d'écran où apparaissent les bannières de notification.</summary>
public enum NotificationPosition
{
    BottomRight,
    BottomLeft,
    TopRight,
    TopLeft,
}

/// <summary>Animation d'apparition d'une bannière de notification.</summary>
public enum NotificationAnimation
{
    Slide,
    Fade,
    None,
}

/// <summary>Lecture/écriture JSON des <see cref="NotificationSettings"/>.</summary>
public static class NotificationSettingsStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string DefaultPath => Path.Combine(DeskPaths.Root, "Taskbar", "notifications.json");

    public static string GetPathForProfile(string? profileSlug = null)
    {
        if (string.IsNullOrWhiteSpace(profileSlug))
            return DefaultPath;
        return Path.Combine(Path.GetDirectoryName(DefaultPath)!, $"notifications-{profileSlug}.json");
    }

    public static NotificationSettings Load(string? path = null, string? profileSlug = null)
    {
        string file = path ?? GetPathForProfile(profileSlug);
        try
        {
            if (!File.Exists(file)) return NotificationSettings.Default();
            var settings = JsonSerializer.Deserialize<NotificationSettings>(File.ReadAllText(file), Options);
            if (settings is null) return NotificationSettings.Default();
            return settings;
        }
        catch
        {
            return NotificationSettings.Default();
        }
    }

    public static void Save(NotificationSettings settings, string? path = null, string? profileSlug = null)
    {
        string file = path ?? GetPathForProfile(profileSlug);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        string tmp = file + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(settings, Options));
        File.Move(tmp, file, overwrite: true);
    }
}
