using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using DeskSphere.Core;
using DeskSphere.Core.Taskbar;

namespace DeskSphere.App.Taskbar;

/// <summary>
/// Garde-fou de restauration de la barre des tâches native Windows.
///
/// Deux modes d'utilisation :
/// 1. Processus séparé : lancé avec `--watchdog <pidParent>` par l'hôte DeskSphere au démarrage.
///    Il surveille le processus parent et, à sa disparition (crash ou arrêt), restaure
///    Shell_TrayWnd / Shell_SecondaryTrayWnd (SW_SHOW + ABM_NEW + ABM_SETPOS + déccloak).
///    C'est la garantie « la barre revient toujours » des dépôts Pilune / Smooth / WinRust.
/// 2. Restauration à la demande : lancé avec `--restore` (ou appelé statiquement
///    via RestoreNativeTaskbar()) pour ramener immédiatement la barre native.
///
/// Aucun registre n'est modifié. L'état des barres (rect, bord, visibilité) est sauvegardé
/// dans un fichier JSON au début du masquage pour restauration après crash brutal.
/// </summary>
public static class TaskbarRestoreWatcher
{
    private const uint AbmNew = 0x00000000;
    private const uint AbmRemove = 0x00000001;
    private const uint AbmGetTaskbarPos = 0x00000005;
    private const uint AbmSetPos = 0x00000003;

    private const uint AbeLeft = 1;
    private const uint AbeTop = 0;
    private const uint AbeRight = 2;
    private const uint AbeBottom = 3;

    private const int SwHide = 0;
    private const int SwShow = 5;

    private const uint DwmwaCloaked = 14;

    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;

    /// <summary>Chemin du fichier d'état des barres natives (sauvegarde avant masquage).</summary>
    private static readonly string StateFilePath =
        Path.Combine(DeskPaths.Root, "Taskbar", "native-taskbar-state.json");

    /// <summary>
    /// Sauvegarde l'état courant de toutes les barres natives avant masquage.
    /// Appelé par NativeTaskbarHiderService à chaque Hide().
    /// </summary>
    public static void SaveTrayState(IntPtr hwnd, PixelRect monitor, PixelRect originalRect, uint originalEdge, bool wasVisible)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StateFilePath)!);
            var entry = new TrayStateEntry
            {
                Handle = hwnd.ToInt64(),
                MonitorLeft = monitor.Left,
                MonitorTop = monitor.Top,
                MonitorRight = monitor.Right,
                MonitorBottom = monitor.Bottom,
                RectLeft = originalRect.Left,
                RectTop = originalRect.Top,
                RectRight = originalRect.Right,
                RectBottom = originalRect.Bottom,
                Edge = originalEdge,
                WasVisible = wasVisible,
            };

            List<TrayStateEntry> entries = LoadAllEntries();
            entries.RemoveAll(e => e.Handle == entry.Handle);
            entries.Add(entry);

            var json = System.Text.Json.JsonSerializer.Serialize(entries, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(StateFilePath, json, new System.Text.UTF8Encoding(false));
        }
        catch { /* secours seulement : ne jamais bloquer le masquage */ }
    }

    /// <summary>
    /// Restaure toutes les barres natives dont l'état est connu (ou toutes les
    /// Shell_TrayWnd trouvées si aucun fichier d'état n'existe).
    /// Retourne le nombre de barres restaurées.
    /// </summary>
    public static int RestoreNativeTaskbar()
    {
        int restored = 0;
        try
        {
            var entries = LoadAllEntries();
            var knownHandles = new HashSet<long>(entries.Select(e => e.Handle));

            EnumWindows((hwnd, _) =>
            {
                try
                {
                    var sb = new StringBuilder(256);
                    GetClassName(hwnd, sb, 256);
                    string cls = sb.ToString();
                    if (cls != "Shell_TrayWnd" && cls != "Shell_SecondaryTrayWnd")
                        return true;

                    // Si l'état est connu, restaurer la position et le bord d'origine.
                    if (knownHandles.Contains(hwnd.ToInt64()))
                    {
                        var entry = entries.First(e => e.Handle == hwnd.ToInt64());
                        var rect = new PixelRect(entry.RectLeft, entry.RectTop, entry.RectRight, entry.RectBottom);
                        if (rect.Width > 0 && rect.Height > 0)
                            SetWindowPos(hwnd, IntPtr.Zero, rect.Left, rect.Top, rect.Width, rect.Height, SwpNoZOrder | SwpNoActivate);
                        ShowWindow(hwnd, SwShow);
                        int cloak = 0; DwmSetWindowAttribute(hwnd, DwmwaCloaked, ref cloak, Marshal.SizeOf<int>());
                        var data = MakeAppBarData(hwnd, entry.Edge, rect);
                        SHAppBarMessage(AbmNew, ref data);
                        SHAppBarMessage(AbmSetPos, ref data);
                    }
                    else
                    {
                        // État inconnu : réafficher simplement et ré-enregistrer sur le bord détecté.
                        ShowWindow(hwnd, SwShow);
                        int cloak = 0; DwmSetWindowAttribute(hwnd, DwmwaCloaked, ref cloak, Marshal.SizeOf<int>());
                        var data = MakeAppBarData(hwnd);
                        uint ok = SHAppBarMessage(AbmGetTaskbarPos, ref data);
                        if (ok != 0)
                        {
                            SetWindowPos(hwnd, IntPtr.Zero, data.Rc.Left, data.Rc.Top, data.Rc.Right - data.Rc.Left, data.Rc.Bottom - data.Rc.Top, SwpNoZOrder | SwpNoActivate);
                            var d2 = MakeAppBarData(hwnd, data.UEdge, new PixelRect(data.Rc.Left, data.Rc.Top, data.Rc.Right, data.Rc.Bottom));
                            SHAppBarMessage(AbmNew, ref d2);
                            SHAppBarMessage(AbmSetPos, ref d2);
                        }
                    }

                    restored++;
                }
                catch { /* fenêtre disparue pendant l'énumération */ }
                return true;
            }, IntPtr.Zero);

            // Nettoyer le fichier d'état après restauration réussie.
            if (restored > 0 && File.Exists(StateFilePath))
            {
                try { File.Delete(StateFilePath); } catch { /* ignore */ }
            }
        }
        catch (Exception ex)
        {
            FileLog.Write("taskbar", $"TaskbarRestoreWatcher.RestoreNativeTaskbar échoué : {ex.Message}");
        }
        return restored;
    }

    /// <summary>
    /// Lance la surveillance d'un processus parent. Quand celui-ci se termine,
    /// restaure la barre native puis se termine.
    /// À appeler depuis le point d'entrée quand l'argument --watchdog <pid> est présent.
    /// </summary>
    public static int WatchProcess(int parentProcessId)
    {
        try
        {
            var parent = Process.GetProcessById(parentProcessId);
            parent.WaitForExit();

            // Petit délai pour laisser l'hôte restaurer proprement s'il s'est arrêté normalement.
            Thread.Sleep(2000);

            int restored = RestoreNativeTaskbar();
            FileLog.Write("taskbar", $"Watchdog : processus parent {parentProcessId} terminé, barres restaurées={restored}");
            return restored;
        }
        catch (Exception ex)
        {
            FileLog.Write("taskbar", $"Watchdog : échec surveillance PID {parentProcessId} : {ex.Message}");
            return 0;
        }
    }

    // ---------- État sérialisé ----------

    private sealed class TrayStateEntry
    {
        public long Handle { get; set; }
        public int MonitorLeft { get; set; }
        public int MonitorTop { get; set; }
        public int MonitorRight { get; set; }
        public int MonitorBottom { get; set; }
        public int RectLeft { get; set; }
        public int RectTop { get; set; }
        public int RectRight { get; set; }
        public int RectBottom { get; set; }
        public uint Edge { get; set; }
        public bool WasVisible { get; set; }
    }

    private static List<TrayStateEntry> LoadAllEntries()
    {
        try
        {
            if (!File.Exists(StateFilePath)) return new List<TrayStateEntry>();
            var json = File.ReadAllText(StateFilePath);
            var entries = System.Text.Json.JsonSerializer.Deserialize<List<TrayStateEntry>>(json);
            return entries ?? new List<TrayStateEntry>();
        }
        catch { return new List<TrayStateEntry>(); }
    }

    // ---------- Win32 ----------

    [StructLayout(LayoutKind.Sequential)]
    private struct AppBarData
    {
        public uint CbSize;
        public IntPtr HWnd;
        public uint UCallbackMessage;
        public uint UEdge;
        public Rect Rc;
        public IntPtr LParam;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    private static AppBarData MakeAppBarData(IntPtr hwnd) => new()
    {
        CbSize = (uint)Marshal.SizeOf<AppBarData>(),
        HWnd = hwnd,
        UCallbackMessage = 0,
        UEdge = 0,
        Rc = new Rect(),
        LParam = IntPtr.Zero,
    };

    private static AppBarData MakeAppBarData(IntPtr hwnd, uint edge, PixelRect rect) => new()
    {
        CbSize = (uint)Marshal.SizeOf<AppBarData>(),
        HWnd = hwnd,
        UCallbackMessage = 0,
        UEdge = edge,
        Rc = new Rect { Left = rect.Left, Top = rect.Top, Right = rect.Right, Bottom = rect.Bottom },
        LParam = IntPtr.Zero,
    };

    private delegate bool EnumProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumProc callback, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, StringBuilder className, int maxCount);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hwnd, int command);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, uint attribute, ref int value, int size);

    [DllImport("shell32.dll")]
    private static extern uint SHAppBarMessage(uint message, ref AppBarData data);
}
