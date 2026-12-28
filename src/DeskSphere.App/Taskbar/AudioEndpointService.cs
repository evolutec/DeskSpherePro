using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using DeskSphere.Core;

namespace DeskSphere.App.Taskbar;

/// <summary>
/// Volume système via CoreAudio (IMMDeviceEnumerator → IAudioEndpointVolume) :
/// permet un flyout volume intégré à la barre DeskSphere au lieu du flyout
/// natif ancré sur la barre Windows. Tous les échecs dégradent en « indisponible ».
/// Les HRESULT des étapes critiques sont journalisés (PreserveSig).
/// Les types COM sont au niveau namespace ( internal) : des interfaces ComImport
/// privées imbriquées ne sont pas implémentables par le RCW (cast toujours null —
/// cause racine historique du « audio indisponible »).
/// </summary>
public static class AudioEndpointService
{
    public sealed record AudioState(float Scalar, bool Muted, string DeviceName);

    private static readonly Guid IidAudioEndpointVolume = new("5CDF2C82-841E-4546-9722-0CF74078229A");

    // PKEY_Device_FriendlyName : {A45C254E-DF1C-4EFD-8020-67D146A850E0}, pid 14.
    private static readonly AudioPropertyKey PkeyDeviceFriendlyName = new(
        new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 14);

    /// <summary>État courant du périphérique de sortie par défaut (multimédia), ou null si indisponible.</summary>
    public static AudioState? GetState()
    {
        return ExecuteOnSTA(() => GetStateInternal());
    }

    /// <summary>Règle le volume maître (0..1) du périphérique par défaut. Retourne false en cas d'échec.</summary>
    public static bool SetVolume(float scalar)
    {
        return ExecuteOnSTA(() => WithVolume(v => { v.SetMasterVolumeLevelScalar(Math.Clamp(scalar, 0f, 1f), Guid.Empty); return true; }));
    }

    /// <summary>Active/coupe le son du périphérique par défaut.</summary>
    public static bool SetMuted(bool muted)
    {
        return ExecuteOnSTA(() => WithVolume(v => { v.SetMute(muted, Guid.Empty); return true; }));
    }

    /// <summary>Énumère les périphériques de sortie (rendu) disponibles.</summary>
    public static IReadOnlyList<AudioDeviceRecord> GetOutputDevices() => AudioServiceExtended.GetOutputDevices();

    /// <summary>Énumère les périphériques de capture (micro) disponibles.</summary>
    public static IReadOnlyList<AudioDeviceRecord> GetInputDevices() => AudioServiceExtended.GetInputDevices();

    /// <summary>Retourne le périphérique de sortie par défaut.</summary>
    public static AudioDeviceRecord? GetDefaultOutputDevice() => AudioServiceExtended.GetDefaultOutputDevice();

    /// <summary>Retourne le périphérique de capture (micro) par défaut.</summary>
    public static AudioDeviceRecord? GetDefaultCaptureDevice() => AudioServiceExtended.GetDefaultCaptureDevice();

    /// <summary>Énumère les sessions audio actives avec leur volume individuel (volume par application).</summary>
    public static IReadOnlyList<AudioSessionRecord> GetAudioSessions() => AudioServiceExtended.GetAudioSessions();

    /// <summary>Règle le volume (0..1) d'un périphérique de sortie spécifique par son ID.</summary>
    public static AudioOperationResult SetVolumeOnDevice(string deviceId, float scalar) =>
        AudioServiceExtended.SetVolumeOnDevice(deviceId, scalar);

    /// <summary>Active/coupe le son d'un périphérique spécifique par son ID.</summary>
    public static AudioOperationResult SetMutedOnDevice(string deviceId, bool muted) =>
        AudioServiceExtended.SetMutedOnDevice(deviceId, muted);

    /// <summary>Règle le volume du périphérique de capture par défaut (micro, 0..1).</summary>
    public static AudioOperationResult SetCaptureVolume(float scalar) =>
        AudioServiceExtended.SetCaptureVolume(scalar);

    /// <summary>Active/coupe le son du périphérique de capture par défaut (micro).</summary>
    public static AudioOperationResult SetCaptureMuted(bool muted) =>
        AudioServiceExtended.SetCaptureMuted(muted);

    private static T ExecuteOnSTA<T>(Func<T> action)
    {
        // Le thread UI WPF est déjà STA : pas de thread superflu dans ce cas.
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
        {
            try { return action(); }
            catch (Exception ex)
            {
                FileLog.Write("taskbar", $"AudioEndpointService (thread STA courant) échoué : {ex.GetType().Name} {ex.Message}");
                return default!;
            }
        }

        T result = default!;
        var t = new Thread(() =>
        {
            try { result = action(); }
            catch (Exception ex)
            {
                FileLog.Write("taskbar", $"AudioEndpointService (thread STA dédié) échoué : {ex.GetType().Name} {ex.Message}");
                result = default!;
            }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        if (!t.Join(5000))
        {
            FileLog.Write("taskbar", "AudioEndpointService : thread STA dédié toujours en vie après 5000 ms (abandon)");
        }
        return result!;
    }

    private static AudioState? GetStateInternal()
    {
        object? enumeratorObj = null;
        IMMDevice? device = null;
        IAudioEndpointVolume? volume = null;
        IPropertyStore? store = null;
        AudioPropVariant nameVariant = default;
        bool nameVariantSet = false;
        try
        {
            enumeratorObj = Activator.CreateInstance(typeof(MMDeviceEnumeratorClass));
            if (enumeratorObj is not IMMDeviceEnumerator enumerator)
            {
                FileLog.Write("taskbar", $"Audio : cast IMMDeviceEnumerator impossible (type={enumeratorObj?.GetType().FullName ?? "null"})");
                return null;
            }

            int hr = enumerator.GetDefaultAudioEndpoint(0 /* eRender */, 1 /* eMultimedia */, out device);
            if (hr != 0 || device is null)
            {
                FileLog.Write("taskbar", $"Audio : GetDefaultAudioEndpoint hr=0x{hr:X8} device={(device is null ? "null" : "ok")}");
                return null;
            }

            Guid volumeIid = IidAudioEndpointVolume;
            hr = device.Activate(ref volumeIid, 23 /* CLSCTX_ALL */, IntPtr.Zero, out object volumeObj);
            volume = volumeObj as IAudioEndpointVolume;
            if (hr != 0 || volume is null)
            {
                FileLog.Write("taskbar", $"Audio : Activate(IAudioEndpointVolume) hr=0x{hr:X8} volume={(volume is null ? "cast null" : "ok")} type={volumeObj?.GetType().FullName ?? "null"}");
                return null;
            }

            volume.GetMasterVolumeLevelScalar(out float scalar);
            volume.GetMute(out bool muted);

            string deviceName = "";
            try
            {
                device.OpenPropertyStore(0 /* STGM_READ */, out store);
                if (store is not null)
                {
                    AudioPropertyKey friendlyNameKey = PkeyDeviceFriendlyName;
                    store.GetValue(ref friendlyNameKey, out nameVariant);
                    nameVariantSet = true;
                    if (nameVariant.Vt == 31 /* VT_LPWSTR */ && nameVariant.Pointer != IntPtr.Zero)
                    {
                        deviceName = Marshal.PtrToStringUni(nameVariant.Pointer) ?? "";
                    }
                }
            }
            catch { /* nom seulement : le volume reste utilisable */ }

            return new AudioState(Math.Clamp(scalar, 0f, 1f), muted, deviceName);
        }
        catch (Exception ex)
        {
            FileLog.Write("taskbar", $"AudioEndpointService.GetState échoué : {ex.GetType().Name} {ex.Message}");
            return null;
        }
        finally
        {
            if (nameVariantSet) { try { PropVariantClear(ref nameVariant); } catch { /* déjà libéré */ } }
            Release(store); Release(volume); Release(device); Release(enumeratorObj);
        }
    }

    private static bool WithVolume(Func<IAudioEndpointVolume, bool> action)
    {
        object? enumeratorObj = null;
        IMMDevice? device = null;
        IAudioEndpointVolume? volume = null;
        try
        {
            enumeratorObj = Activator.CreateInstance(typeof(MMDeviceEnumeratorClass));
            if (enumeratorObj is not IMMDeviceEnumerator enumerator) return false;
            int hr = enumerator.GetDefaultAudioEndpoint(0, 1, out device);
            if (hr != 0 || device is null) return false;
            Guid volumeIid = IidAudioEndpointVolume;
            hr = device.Activate(ref volumeIid, 23, IntPtr.Zero, out object volumeObj);
            volume = volumeObj as IAudioEndpointVolume;
            return hr == 0 && volume is not null && action(volume);
        }
        catch (Exception ex)
        {
            FileLog.Write("taskbar", $"AudioEndpointService.WithVolume échoué : {ex.GetType().Name} {ex.Message}");
            return false;
        }
        finally
        {
            Release(volume); Release(device); Release(enumeratorObj);
        }
    }

    internal static void Release(object? comObject)
    {
        if (comObject is null) return;
        try { Marshal.FinalReleaseComObject(comObject); } catch { /* déjà détaché */ }
    }

    [DllImport("ole32.dll")]
    internal static extern int PropVariantClear(ref AudioPropVariant variant);
}

/// <summary>PROPERTYKEY (struct Win32 passée à IPropertyStore) — niveau namespace pour les signatures COM.</summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal struct AudioPropertyKey
{
    public AudioPropertyKey(Guid formatId, uint propertyId) { FormatId = formatId; PropertyId = propertyId; }
    public Guid FormatId;
    public uint PropertyId;
}

/// <summary>PROPVARIANT simplifié (VT_LPWSTR uniquement utilisé ici) — niveau namespace pour les signatures COM.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct AudioPropVariant
{
    public ushort Vt;
    public ushort Reserved1;
    public ushort Reserved2;
    public ushort Reserved3;
    public IntPtr Pointer;
}

// ----- Types COM CoreAudio (niveau namespace : requis pour les casts RCW) -----

[ComImport]
[Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
[ClassInterface(ClassInterfaceType.None)]
internal class MMDeviceEnumeratorClass
{
}

[ComImport]
[Guid("A95664D2-9614-4F35-A0AE-978E88E0D66C")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDeviceEnumerator
{
    void EnumAudioEndpoints(int dataFlow, int stateMask, IntPtr devices);

    [PreserveSig]
    int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);

    void GetDevice(string id, out IMMDevice device);
    void RegisterEndpointNotificationCallback(IntPtr callback);
    void UnregisterEndpointNotificationCallback(IntPtr callback);
}

[ComImport]
[Guid("D666063F-1587-4E43-81F1-B948E807363F")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDevice
{
    [PreserveSig]
    int Activate(ref Guid interfaceId, int classContext, IntPtr activationParams,
        [MarshalAs(UnmanagedType.IUnknown)] out object instance);

    void OpenPropertyStore(int access, out IPropertyStore store);
    void GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    void SetState(int state);
}

[ComImport]
[Guid("886D8EEB-8CF2-4B89-A7A3-65A85C3038A6")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPropertyStore
{
    void GetValue(ref AudioPropertyKey key, out AudioPropVariant value);
    void SetValue(ref AudioPropertyKey key, ref AudioPropVariant value);
    void Commit();
}

[ComImport]
[Guid("5CDF2C82-841E-4546-9722-0CF74078229A")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioEndpointVolume
{
    void RegisterCallback(IntPtr callback);
    void UnregisterCallback(IntPtr callback);
    void GetChannelCount(out uint count);
    void SetMasterVolumeLevel(float levelDb, Guid eventContext);
    void SetMasterVolumeLevelScalar(float level, Guid eventContext);
    void GetMasterVolumeLevel(out float levelDb);
    void GetMasterVolumeLevelScalar(out float level);
    void SetChannelVolumeLevel(uint channel, float levelDb, Guid eventContext);
    void SetChannelVolumeLevelScalar(uint channel, float level, Guid eventContext);
    void GetChannelVolumeLevel(uint channel, out float levelDb);
    void GetChannelVolumeLevelScalar(uint channel, out float level);
    void SetMute([MarshalAs(UnmanagedType.Bool)] bool muted, Guid eventContext);
    void GetMute([MarshalAs(UnmanagedType.Bool)] out bool muted);
}
