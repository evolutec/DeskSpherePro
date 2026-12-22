using System;
using System.Runtime.InteropServices;

namespace DeskSphere.App.Taskbar;

/// <summary>
/// Envoi d'entrées synthétiques (SendInput) : chord Win+Tab pour l'Affichage des
/// tâches Windows, et clic absolu aux coordonnées écran — utilisé en repli quand
/// l'activation UIA d'un bouton tray natif n'est pas disponible (la barre custom
/// est alors masquée le temps du clic, sinon c'est elle qui recevrait le message).
/// </summary>
public static class SystemInput
{
    /// <summary>Ouvre (ou ferme) le menu Démarrer natif : appui simple sur la touche Windows.</summary>
    public static bool OpenStartMenu()
    {
        var inputs = new[]
        {
            KeyboardInput(VK_LWIN, keyUp: false),
            KeyboardInput(VK_LWIN, keyUp: true),
        };
        return SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>()) > 0;
    }

    /// <summary>Ouvre l'Affichage des tâches (aperçu des bureaux virtuels) via Win+Tab.</summary>
    public static bool OpenTaskView()
    {
        var inputs = new[]
        {
            KeyboardInput(VK_LWIN, keyUp: false),
            KeyboardInput(VK_TAB, keyUp: false),
            KeyboardInput(VK_TAB, keyUp: true),
            KeyboardInput(VK_LWIN, keyUp: true),
        };
        return SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>()) > 0;
    }

    /// <summary>Bascule les paramètres rapides Windows via Win+A.</summary>
    public static bool ToggleQuickSettings()
    {
        var inputs = new[]
        {
            KeyboardInput(VK_LWIN, keyUp: false),
            KeyboardInput(VK_A, keyUp: false),
            KeyboardInput(VK_A, keyUp: true),
            KeyboardInput(VK_LWIN, keyUp: true),
        };
        uint sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>());
        if (sent == inputs.Length) return true;

        int error = Marshal.GetLastWin32Error();
        if (sent > 0)
        {
            var release = new[] { KeyboardInput(VK_A, keyUp: true), KeyboardInput(VK_LWIN, keyUp: true) };
            if (SendInput((uint)release.Length, release, Marshal.SizeOf<Input>()) != release.Length)
                DeskSphere.Core.FileLog.Write("taskbar", "QS : relâchement des touches synthétiques incomplet");
        }
        DeskSphere.Core.FileLog.Write("taskbar", $"QS : raccourci Win+A incomplet ({sent}/{inputs.Length}, erreur Win32 {error})");
        return false;
    }

    /// <summary>Ouvre le centre de notifications Windows via Win+N.</summary>
    public static bool ToggleNotificationCenter()
    {
        var inputs = new[]
        {
            KeyboardInput(VK_LWIN, keyUp: false),
            KeyboardInput(VK_N, keyUp: false),
            KeyboardInput(VK_N, keyUp: true),
            KeyboardInput(VK_LWIN, keyUp: true),
        };
        uint sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>());
        if (sent == inputs.Length) return true;

        int error = Marshal.GetLastWin32Error();
        if (sent > 0)
        {
            var release = new[] { KeyboardInput(VK_N, keyUp: true), KeyboardInput(VK_LWIN, keyUp: true) };
            if (SendInput((uint)release.Length, release, Marshal.SizeOf<Input>()) != release.Length)
                DeskSphere.Core.FileLog.Write("taskbar", "NC : relâchement des touches synthétiques incomplet");
        }
        DeskSphere.Core.FileLog.Write("taskbar", $"NC : raccourci Win+N incomplet ({sent}/{inputs.Length}, erreur Win32 {error})");
        return false;
    }

    /// <summary>Clic (gauche ou droit) aux coordonnées physiques écran données.</summary>
    public static bool ClickAt(int xPx, int yPx, bool rightButton)
    {
        int virtualLeft = GetSystemMetrics(SM_XVIRTUALSCREEN);
        int virtualTop = GetSystemMetrics(SM_YVIRTUALSCREEN);
        int virtualWidth = Math.Max(1, GetSystemMetrics(SM_CXVIRTUALSCREEN));
        int virtualHeight = Math.Max(1, GetSystemMetrics(SM_CYVIRTUALSCREEN));
        uint dx = (uint)(((long)(xPx - virtualLeft) * 65535) / virtualWidth);
        uint dy = (uint)(((long)(yPx - virtualTop) * 65535) / virtualHeight);

        uint downFlag = rightButton ? MOUSEEVENTF_RIGHTDOWN : MOUSEEVENTF_LEFTDOWN;
        uint upFlag = rightButton ? MOUSEEVENTF_RIGHTUP : MOUSEEVENTF_LEFTUP;
        var inputs = new[]
        {
            MouseInput(dx, dy, downFlag | MOUSEEVENTF_ABSOLUTE),
            MouseInput(dx, dy, upFlag | MOUSEEVENTF_ABSOLUTE),
        };
        return SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>()) > 0;
    }

    private static Input KeyboardInput(int virtualKey, bool keyUp) => new()
    {
        Type = INPUT_KEYBOARD,
        Union = new InputUnion
        {
            Keyboard = new KeyboardInputData
            {
                Vk = (ushort)virtualKey,
                Flags = keyUp ? KEYEVENTF_KEYUP : 0,
            },
        },
    };

    private static Input MouseInput(uint dx, uint dy, uint flags) => new()
    {
        Type = INPUT_MOUSE,
        Union = new InputUnion
        {
            Mouse = new MouseInputData
            {
                Dx = unchecked((int)dx),
                Dy = unchecked((int)dy),
                Flags = flags,
            },
        },
    };

    private const int INPUT_MOUSE = 0;
    private const int INPUT_KEYBOARD = 1;
    private const ushort VK_TAB = 0x09;
    private const ushort VK_A = 0x41;
    private const ushort VK_N = 0x4E;
    private const ushort VK_LWIN = 0x5B;
    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    private const uint MOUSEEVENTF_LEFTUP = 0x0004;
    private const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
    private const uint MOUSEEVENTF_RIGHTUP = 0x0010;
    private const uint MOUSEEVENTF_ABSOLUTE = 0x8000;
    private const int SM_XVIRTUALSCREEN = 76;
    private const int SM_YVIRTUALSCREEN = 77;
    private const int SM_CXVIRTUALSCREEN = 78;
    private const int SM_CYVIRTUALSCREEN = 79;

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public InputUnion Union;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)]
        public MouseInputData Mouse;

        [FieldOffset(0)]
        public KeyboardInputData Keyboard;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInputData
    {
        public ushort Vk;
        public ushort Scan;
        public uint Flags;
        public uint Time;
        public UIntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInputData
    {
        public int Dx;
        public int Dy;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public UIntPtr ExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, Input[] inputs, int size);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);
}
