using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace DeskSphere.App.Taskbar;

/// <summary>
/// Résolution des raccourcis .lnk via IShellLink/IPersistFile (COM shell, aucune
/// dépendance tierce) : chemin cible, arguments et répertoire de travail, utilisés
/// pour l'icône et le rapprochement épinglé/fenêtre ouverte de la barre custom.
/// </summary>
public static class ShortcutResolver
{
    /// <summary>Si <paramref name="path"/> est un .lnk, retourne sa cible ; sinon retourne le chemin inchangé.</summary>
    public static bool TryResolve(string? path, out string targetPath, out string arguments, out string workingDirectory)
    {
        targetPath = path ?? "";
        arguments = "";
        workingDirectory = "";
        if (string.IsNullOrWhiteSpace(path) ||
            !string.Equals(Path.GetExtension(path), ".lnk", StringComparison.OrdinalIgnoreCase))
        {
            return !string.IsNullOrWhiteSpace(path);
        }

        object? linkObj = null;
        IntPtr persistFile = IntPtr.Zero;
        try
        {
            var type = Type.GetTypeFromCLSID(ShellLinkClsid);
            if (type is null) return false;
            linkObj = Activator.CreateInstance(type);
            if (linkObj is null) return false;

            persistFile = Marshal.GetComInterfaceForObject(linkObj, typeof(IPersistFile));
            var persist = (IPersistFile)Marshal.GetTypedObjectForIUnknown(persistFile, typeof(IPersistFile));
            Marshal.ThrowExceptionForHR(persist.Load(path, 0));

            var shellLink = (IShellLinkW)linkObj;
            var target = new StringBuilder(1024);
            Marshal.ThrowExceptionForHR(shellLink.GetPath(target, target.Capacity, IntPtr.Zero, 0));
            if (target.Length > 0) targetPath = target.ToString();

            var args = new StringBuilder(1024);
            if (shellLink.GetArguments(args, args.Capacity) == 0) arguments = args.ToString();

            var workDir = new StringBuilder(1024);
            if (shellLink.GetWorkingDirectory(workDir, workDir.Capacity) == 0) workingDirectory = workDir.ToString();

            return targetPath.Length > 0;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (persistFile != IntPtr.Zero) Marshal.Release(persistFile);
            if (linkObj is not null && Marshal.IsComObject(linkObj)) Marshal.ReleaseComObject(linkObj);
        }
    }

    private static readonly Guid ShellLinkClsid = new("00021401-0000-0000-C000-000000000046");

    // Interfaces COM shell déclarées en ordre vtable (après QueryInterface/AddRef/Release
    // implicites de InterfaceIsIUnknown) : IPersist::GetClassID puis les méthodes propres.
    [ComImport]
    [Guid("0000010b-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPersistFile
    {
        [PreserveSig]
        int GetClassID(out Guid classId);

        [PreserveSig]
        int Load([MarshalAs(UnmanagedType.LPWStr)] string fileName, uint mode);

        [PreserveSig]
        int Save([MarshalAs(UnmanagedType.LPWStr)] string? fileName, [MarshalAs(UnmanagedType.Bool)] bool remember);

        [PreserveSig]
        int SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string? fileName);

        [PreserveSig]
        int GetCurFile(out IntPtr fileName);
    }

    [ComImport]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        [PreserveSig]
        int GetClassID(out Guid classId);

        [PreserveSig]
        int Load([MarshalAs(UnmanagedType.LPWStr)] string fileName, uint mode);

        [PreserveSig]
        int Save([MarshalAs(UnmanagedType.LPWStr)] string? fileName, [MarshalAs(UnmanagedType.Bool)] bool remember);

        [PreserveSig]
        int SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string? fileName);

        [PreserveSig]
        int GetCurFile(out IntPtr fileName);

        [PreserveSig]
        int GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int maxPath, IntPtr findData, uint flags);

        [PreserveSig]
        int GetIDList(out IntPtr pidl);

        [PreserveSig]
        int SetIDList(IntPtr pidl);

        [PreserveSig]
        int GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, int maxName);

        [PreserveSig]
        int SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);

        [PreserveSig]
        int GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder workDir, int maxWorkDir);

        [PreserveSig]
        int SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string workDir);

        [PreserveSig]
        int GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder arguments, int maxArguments);

        [PreserveSig]
        int SetArguments([MarshalAs(UnmanagedType.LPWStr)] string arguments);

        [PreserveSig]
        int GetHotKey(out short hotKey);

        [PreserveSig]
        int SetHotKey(short hotKey);

        [PreserveSig]
        int GetShowCmd(out int showCmd);

        [PreserveSig]
        int SetShowCmd(int showCmd);

        [PreserveSig]
        int GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder iconPath, int maxIconPath, out int iconIndex);

        [PreserveSig]
        int SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string iconPath, int iconIndex);

        [PreserveSig]
        int SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string relativePath, uint reserved);

        [PreserveSig]
        int Resolve(IntPtr hwnd, uint flags);

        [PreserveSig]
        int SetPath([MarshalAs(UnmanagedType.LPWStr)] string path);
    }
}
