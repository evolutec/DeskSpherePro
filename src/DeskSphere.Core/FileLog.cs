namespace DeskSphere.Core;

/// <summary>
/// Journal local minimal (plan §2.6) : un fichier par jour sous Logs\, rétention 7 jours.
/// Volontairement sans dépendance externe ; jamais de secrets ni d'arguments de processus bruts.
/// </summary>
public static class FileLog
{
    private static readonly object Gate = new();

    /// <summary>Rétention des journaux (jours), configurée par DeskSphereOptions (défaut 7).</summary>
    public static int RetentionDays { get; private set; } = 7;

    public static void Configure(int retentionDays) =>
        RetentionDays = retentionDays < 1 ? 7 : retentionDays;

    public static void Write(string kind, string message)
    {
        try
        {
            DeskPaths.EnsureCreated();
            PruneOldLogs();
            var file = Path.Combine(DeskPaths.LogsDir, $"desksphere-{DateTime.Now:yyyyMMdd}.log");
            var line = $"{DateTime.Now:HH:mm:ss.fff} [{kind}] {message}{Environment.NewLine}";
            lock (Gate) File.AppendAllText(file, line);
        }
        catch
        {
            // Le journal ne doit jamais faire échouer l'action journalisée.
        }
    }

    /// <summary>
    /// Lit les <paramref name="maxLines"/> dernières lignes du journal du jour,
    /// triées de la plus récente à la plus ancienne.
    /// </summary>
    public static string[] ReadRecentLines(int maxLines = 200)
    {
        try
        {
            var file = Path.Combine(DeskPaths.LogsDir, $"desksphere-{DateTime.Now:yyyyMMdd}.log");
            if (!File.Exists(file))
                return Array.Empty<string>();

            string[] lines;
            lock (Gate)
            {
                using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var sr = new StreamReader(fs);
                var list = new List<string>();
                while (sr.ReadLine() is { } line)
                    list.Add(line);
                lines = list.ToArray();
            }

            if (lines.Length == 0)
                return Array.Empty<string>();

            int skip = Math.Max(0, lines.Length - maxLines);
            var recent = new string[lines.Length - skip];
            for (int i = 0; i < recent.Length; i++)
                recent[i] = lines[lines.Length - 1 - i];
            return recent;
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    /// <summary>Lit l'intégralité du journal du jour, dans l'ordre chronologique.</summary>
    public static string ReadToday()
    {
        try
        {
            var file = Path.Combine(DeskPaths.LogsDir, $"desksphere-{DateTime.Now:yyyyMMdd}.log");
            if (!File.Exists(file))
                return string.Empty;

            lock (Gate)
            {
                using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var sr = new StreamReader(fs);
                return sr.ReadToEnd();
            }
        }
        catch
        {
            return string.Empty;
        }
    }

    /// <summary>
    /// Vide le fichier journal du jour.
    /// </summary>
    public static void ClearToday()
    {
        try
        {
            var file = Path.Combine(DeskPaths.LogsDir, $"desksphere-{DateTime.Now:yyyyMMdd}.log");
            lock (Gate)
            {
                if (File.Exists(file))
                    File.WriteAllText(file, string.Empty);
            }
        }
        catch
        {
            // Ignore si verrouillé.
        }
    }

    private static void PruneOldLogs()
    {
        // Appelé à chaque écriture : coûteux seulement en listing d'un petit dossier.
        var cutoff = DateTime.Now.AddDays(-RetentionDays);
        foreach (var f in Directory.EnumerateFiles(DeskPaths.LogsDir, "desksphere-*.log"))
        {
            try { if (File.GetLastWriteTime(f) < cutoff) File.Delete(f); }
            catch { /* fichier verrouillé : on passe */ }
        }
    }
}
