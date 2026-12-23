using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using DeskSphere.Core;

namespace DeskSphere.App.Taskbar;

/// <summary>
/// Lecture des icônes de zone de notification depuis le registre Windows :
/// HKCU\Control Panel\NotifyIconSettings contient la liste complète des
/// applications de tray (processus, tooltips, ordre, promues/cachées),
/// y compris celles de la zone de débordement (Docker Desktop, pilotes
/// graphiques, etc.) qui n'apparaissent pas toujours dans le pont XAML
/// de l'explorer. Sert de complément à l'énumération UIA de
/// <see cref="NativeTrayService"/>.
///
/// <para>Attention : le registre conserve aussi les entrées HISTORIQUES
/// (applications lancées autrefois, mises à jour, etc.) — jusqu'à ~77
/// sous-clés pour quelques icônes réellement vivantes. <see cref="Enumerate"/>
/// ne retourne que les entrées dont l'exécutable existe ET dont un
/// processus est en cours (ou qui correspondent à un exe lui-même chargé),
/// dédupliquées par chemin d'exécutable. Sans ce filtrage, la barre se
/// remplit de glyphes littéraux.</para>
/// </summary>
public sealed class RegistryTrayService : IDisposable
{
    private const string RegistryKey = @"Control Panel\NotifyIconSettings";

    private static readonly Lazy<Dictionary<string, string>> _guidFolderMap = new Lazy<Dictionary<string, string>>(LoadGuidFolderMap);

    private bool _disposed;

    private static Dictionary<string, string> LoadGuidFolderMap()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var guids = new[]
        {
            "{6D809377-6AF0-444B-8957-A3773F02200E}",
            "{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}",
            "{F38BF404-1D43-42F2-9305-67DE0B28FC23}",
            "{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}"
        };
        foreach (var guid in guids)
        {
            try
            {
                var path = ResolveKnownFolderPath(guid);
                if (!string.IsNullOrWhiteSpace(path))
                    map[guid] = path;
            }
            catch { }
        }
        return map;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int SHGetKnownFolderPath(ref Guid folderId, uint flags, IntPtr token, out IntPtr path);

    private static string? ResolveKnownFolderPath(string guid)
    {
        try
        {
            var g = Guid.Parse(guid);
            if (SHGetKnownFolderPath(ref g, 0, IntPtr.Zero, out var ptr) >= 0 && ptr != IntPtr.Zero)
            {
                var result = Marshal.PtrToStringAuto(ptr);
                Marshal.FreeCoTaskMem(ptr);
                return result;
            }
        }
        catch { }
        return null;
    }

    /// <summary>
    /// Récupère les applications de zone de notification réellement vivantes :
    /// exécutable existant, processus en cours (par nom d'exe), dédupliquées
    /// par nom de processus (plusieurs sous-clés par application sont
    /// possibles : anciens chemins, versions, multi-UID).
    /// </summary>
    public IReadOnlyList<RegistryTrayIcon> Enumerate()
    {
        var byProcessName = new Dictionary<string, RegistryTrayIcon>(StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Exécutable de cet appelant (DeskSphere.App) : ne pas afficher son
        // icône tray registry (la barre custom gère déjà le bouton DeskSphere).
        string? selfPath = Environment.ProcessPath;
        try
        {
            // Noms de processus en cours (cheap, évite Process.GetProcessesByName par entrée).
            var runningNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var proc in Process.GetProcesses())
            {
                try
                {
                    if (!string.IsNullOrWhiteSpace(proc.ProcessName))
                        runningNames.Add(proc.ProcessName);
                }
                catch { /* processus protégé / terminé entre-temps */ }
                finally { proc.Dispose(); }
            }

            using var key = Registry.CurrentUser.OpenSubKey(RegistryKey, writable: false);
            if (key == null) return new List<RegistryTrayIcon>();

            foreach (var subName in key.GetSubKeyNames())
            {
                using var sub = key.OpenSubKey(subName, writable: false);
                if (sub == null) continue;

                var exePath = sub.GetValue("ExecutablePath") as string;
                var initialTooltip = sub.GetValue("InitialTooltip") as string;
                var isPromotedRaw = sub.GetValue("IsPromoted");
                int? isPromoted = isPromotedRaw is int ip ? ip : null;

                var iconSnapshot = sub.GetValue("IconSnapshot") as byte[];

                var resolvedPath = ResolveExecutablePath(exePath);
                string? displayName = !string.IsNullOrWhiteSpace(initialTooltip)
                    ? initialTooltip
                    : resolvedPath != null
                        ? Path.GetFileNameWithoutExtension(resolvedPath)
                        : null;

                if (string.IsNullOrWhiteSpace(displayName) && string.IsNullOrWhiteSpace(resolvedPath))
                    continue;

                // Filtre historique : entrées dont l'exe n'existe plus = bruit.
                if (!string.IsNullOrWhiteSpace(resolvedPath) && !File.Exists(resolvedPath))
                    continue;

                // Exclusion propre : l'exe de cet appelant (DeskSphere.App).
                if (!string.IsNullOrWhiteSpace(resolvedPath) &&
                    string.Equals(resolvedPath, selfPath, StringComparison.OrdinalIgnoreCase))
                    continue;

                // Filtre vivant : un processus doit tourné (par nom d'exe).
                // Les hôtes système (explorer.exe, rundll32.exe…) passent via
                // le même test — ils tournent (ou sont le parent).
                var processName = resolvedPath != null
                    ? Path.GetFileNameWithoutExtension(resolvedPath)
                    : null;
                if (string.IsNullOrWhiteSpace(processName) || !runningNames.Contains(processName))
                    continue;

                // Déduplication par nom de processus (plusieurs sous-clés
                // peuvent pointer vers le même exe sous des chemins différents).
                if (!seen.Add(processName)) continue;

                var icon = new RegistryTrayIcon(resolvedPath, displayName, isPromoted, iconSnapshot);
                byProcessName[processName!] = icon;
            }
        }
        catch (Exception ex)
        {
            FileLog.Write("taskbar", $"Énumération registre tray échouée : {ex.Message}");
        }
        return byProcessName.Values
            .OrderByDescending(i => i.IsPromoted ?? 1)
            .ThenBy(i => i.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static string? ResolveExecutablePath(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath)) return null;

        // Si le chemin commence par un GUID connu {xxxx...}, essayer de le remplacer.
        if (exePath.StartsWith('{'))
        {
            var braceEnd = exePath.IndexOf('}', StringComparison.Ordinal);
            if (braceEnd > 0)
            {
                var guid = exePath.Substring(1, braceEnd - 1);
                if (_guidFolderMap.Value.TryGetValue("{" + guid + "}", out var folderPath))
                {
                    var rest = exePath.Substring(braceEnd + 1);
                    return folderPath + rest;
                }
            }
        }
        return exePath;
    }

    /// <summary>Vérifie si le registre contient des entrées de zone de notification.</summary>
    public bool HasData()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RegistryKey, writable: false);
            if (key == null) return false;
            return key.GetSubKeyNames().Length > 0;
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        GC.SuppressFinalize(this);
    }
}

/// <summary>Une application de zone de notification lue depuis le registre.</summary>
/// <param name="ExecutablePath">Chemin absolu de l'exécutable (préfixes Known Folder déjà résolus).</param>
/// <param name="Name">Tooltip d'origine (`InitialTooltip`), sinon nom de fichier.</param>
/// <param name="IsPromoted">1 = visible dans la barre, 0 = débordement, null (= valeur absente) = promu par défaut.</param>
/// <param name="IconSnapshot">PNG de l'icône (IconSnapshot du registre), ou null.</param>
public sealed record RegistryTrayIcon(string? ExecutablePath, string? Name, int? IsPromoted, byte[]? IconSnapshot = null)
{
    public string DisplayName =>
        !string.IsNullOrWhiteSpace(Name) ? Name :
        !string.IsNullOrWhiteSpace(ExecutablePath)
            ? Path.GetFileNameWithoutExtension(ExecutablePath)
            : "Inconnu";
}
