using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using DeskSphere.Core;
using DeskSphere.Core.Taskbar;

namespace DeskSphere.App.Taskbar;

/// <summary>Périphérique audio (entrée ou sortie) énuméré via IMMDeviceEnumerator.</summary>
public sealed record AudioDeviceRecord(string Id, string Name, bool IsDefault, bool IsCapture);

/// <summary>Session audio active avec contrôle de volume individuel (ISimpleAudioVolume).</summary>
public sealed record AudioSessionRecord(string ProcessName, int ProcessId, string SessionId, float Volume, bool Muted);

/// <summary>Résultat d'opération audio.</summary>
public sealed record AudioOperationResult(bool Success, string? Error);

/// <summary>
/// Extensions audio avancées pour AudioEndpointService : énumération des périphériques,
/// volume par application (sessions ISimpleAudioVolume), contrôle du micro (capture).
/// </summary>
public static class AudioServiceExtended
{
    private static readonly Guid IidAudioEndpointVolume = new("5CDF2C82-841E-4546-9722-0CF74078229A");

    // PKEY_Device_FriendlyName : {A45C254E-DF1C-4EFD-8020-67D146A850E0}, pid 14.
    private static readonly AudioPropertyKey PkeyDeviceFriendlyName = new(
        new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 14);

    /// <summary>Énumère les périphériques de sortie (rendu) disponibles.</summary>
    public static IReadOnlyList<AudioDeviceRecord> GetOutputDevices()
    {
        return EnumDevicesInternal(0 /* eRender */, false);
    }

    /// <summary>Énumère les périphériques de capture (micro) disponibles.</summary>
    public static IReadOnlyList<AudioDeviceRecord> GetInputDevices()
    {
        return EnumDevicesInternal(1 /* eCapture */, true);
    }

    /// <summary>Retourne le périphérique de sortie par défaut.</summary>
    public static AudioDeviceRecord? GetDefaultOutputDevice()
    {
        return GetDefaultDeviceInternal(0 /* eRender */, false);
    }

    /// <summary>Retourne le périphérique de capture (micro) par défaut.</summary>
    public static AudioDeviceRecord? GetDefaultCaptureDevice()
    {
        return GetDefaultDeviceInternal(1 /* eCapture */, true);
    }

    /// <summary>Énumère les sessions audio actives avec leur volume individuel (ISimpleAudioVolume).</summary>
    public static IReadOnlyList<AudioSessionRecord> GetAudioSessions()
    {
        return EnumSessionsInternal();
    }

    /// <summary>Règle le volume (0..1) d'un périphérique de sortie spécifique par son ID.</summary>
    public static AudioOperationResult SetVolumeOnDevice(string deviceId, float scalar)
    {
        return SetVolumeOnDeviceInternal(deviceId, Math.Clamp(scalar, 0f, 1f));
    }

    /// <summary>Active/coupe le son d'un périphérique spécifique par son ID.</summary>
    public static AudioOperationResult SetMutedOnDevice(string deviceId, bool muted)
    {
        return SetMutedOnDeviceInternal(deviceId, muted);
    }

    /// <summary>Règle le volume du périphérique de capture par défaut (micro, 0..1).</summary>
    public static AudioOperationResult SetCaptureVolume(float scalar)
    {
        return SetCaptureVolumeInternal(Math.Clamp(scalar, 0f, 1f));
    }

    /// <summary>Active/coupe le son du périphérique de capture par défaut (micro).</summary>
    public static AudioOperationResult SetCaptureMuted(bool muted)
    {
        return SetCaptureMutedInternal(muted);
    }

    // ---------- Implémentation interne ----------

    private static List<AudioDeviceRecord> EnumDevicesInternal(int dataFlow, bool isCapture)
    {
        var result = new List<AudioDeviceRecord>();
        object? enumeratorObj = null;
        IMMDeviceEnumerator? enumerator = null;
        IntPtr deviceCollection = IntPtr.Zero;
        try
        {
            enumeratorObj = Activator.CreateInstance(typeof(MMDeviceEnumeratorClass));
            if (enumeratorObj is not IMMDeviceEnumerator enumInstance) return result;
            enumerator = enumInstance;

            enumerator.EnumAudioEndpoints(dataFlow, 1 /* all states */, deviceCollection);
            if (deviceCollection == IntPtr.Zero) return result;

            int count = Marshal.ReadInt32(deviceCollection);
            for (int i = 0; i < count; i++)
            {
                IntPtr devicePtr = Marshal.ReadIntPtr(deviceCollection, 4 + i * IntPtr.Size);
                if (devicePtr == IntPtr.Zero) continue;
                var device = Marshal.GetObjectForIUnknown(devicePtr) as IMMDevice;
                if (device is null) continue;

                string id = "", name = "", defaultId = "";
                bool isDefault = false;

                try { device.GetId(out id); } catch { }
                try
                {
                    device.OpenPropertyStore(0 /* STGM_READ */, out IPropertyStore? store);
                    if (store is not null)
                    {
                        var key = PkeyDeviceFriendlyName;
                        store.GetValue(ref key, out AudioPropVariant variant);
                        if (variant.Vt == 31 && variant.Pointer != IntPtr.Zero)
                            name = Marshal.PtrToStringUni(variant.Pointer) ?? "";
                        try { PropVariantClear(ref variant); } catch { }
                        Marshal.FinalReleaseComObject(store);
                    }
                }
                catch { }

                try
                {
                    IMMDevice? defaultDevice = null;
                    int hr = enumerator.GetDefaultAudioEndpoint(dataFlow, 1 /* eMultimedia */, out defaultDevice);
                    if (hr == 0 && defaultDevice is not null)
                    {
                        try { defaultDevice.GetId(out defaultId); } catch { }
                        isDefault = string.Equals(id, defaultId, StringComparison.OrdinalIgnoreCase);
                        Marshal.FinalReleaseComObject(defaultDevice);
                    }
                }
                catch { }

                result.Add(new AudioDeviceRecord(id, name, isDefault, isCapture));
                Marshal.FinalReleaseComObject(device);
            }
        }
        catch (Exception ex)
        {
            FileLog.Write("taskbar", $"AudioServiceExtended.EnumDevicesInternal échoué : {ex.GetType().Name} {ex.Message}");
        }
        finally
        {
            if (deviceCollection != IntPtr.Zero) Marshal.FreeCoTaskMem(deviceCollection);
            Release(enumerator); Release(enumeratorObj);
        }
        return result;
    }

    private static AudioDeviceRecord? GetDefaultDeviceInternal(int dataFlow, bool isCapture)
    {
        object? enumeratorObj = null;
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        try
        {
            enumeratorObj = Activator.CreateInstance(typeof(MMDeviceEnumeratorClass));
            if (enumeratorObj is not IMMDeviceEnumerator enumInstance) return null;
            enumerator = enumInstance;
            int hr = enumerator.GetDefaultAudioEndpoint(dataFlow, 1 /* eMultimedia */, out device);
            if (hr != 0 || device is null) return null;

            string id = "", name = "";
            try { device.GetId(out id); } catch { }
            try
            {
                device.OpenPropertyStore(0, out IPropertyStore? store);
                if (store is not null)
                {
                    var key = PkeyDeviceFriendlyName;
                    store.GetValue(ref key, out AudioPropVariant variant);
                    if (variant.Vt == 31 && variant.Pointer != IntPtr.Zero)
                        name = Marshal.PtrToStringUni(variant.Pointer) ?? "";
                    try { PropVariantClear(ref variant); } catch { }
                    Marshal.FinalReleaseComObject(store);
                }
            }
            catch { }

            return new AudioDeviceRecord(id, name, true, isCapture);
        }
        catch (Exception ex)
        {
            FileLog.Write("taskbar", $"AudioServiceExtended.GetDefaultDeviceInternal échoué : {ex.GetType().Name} {ex.Message}");
            return null;
        }
        finally
        {
            Release(device); Release(enumerator); Release(enumeratorObj);
        }
    }

    private static List<AudioSessionRecord> EnumSessionsInternal()
    {
        var result = new List<AudioSessionRecord>();
        object? enumeratorObj = null;
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        object? sessionEnumeratorObj = null;
        try
        {
            enumeratorObj = Activator.CreateInstance(typeof(MMDeviceEnumeratorClass));
            if (enumeratorObj is not IMMDeviceEnumerator enumInstance) return result;
            enumerator = enumInstance;
            int hr = enumerator.GetDefaultAudioEndpoint(0 /* eRender */, 1 /* eMultimedia */, out device);
            if (hr != 0 || device is null) return result;

            Guid sessionEnumeratorGuid = new("E2F5BB11-0570-40CA-84DD-EEBAF98CDA8C");
            hr = device.Activate(ref sessionEnumeratorGuid, 23, IntPtr.Zero, out sessionEnumeratorObj);
            if (hr != 0 || sessionEnumeratorObj is null) return result;

            int sessionCount = GetSessionCount(sessionEnumeratorObj);
            for (int i = 0; i < sessionCount; i++)
            {
                object? sessionObj = GetSession(sessionEnumeratorObj, i);
                if (sessionObj is null) continue;
                try
                {
                    var record = ReadSessionRecord(sessionObj);
                    if (record is not null) result.Add(record);
                }
                catch { /* session instable : ignorer */ }
                finally { Marshal.FinalReleaseComObject(sessionObj); }
            }
        }
        catch (Exception ex)
        {
            FileLog.Write("taskbar", $"AudioServiceExtended.EnumSessionsInternal échoué : {ex.GetType().Name} {ex.Message}");
        }
        finally
        {
            Release(sessionEnumeratorObj); Release(device); Release(enumerator); Release(enumeratorObj);
        }
        return result;
    }

    private static int GetSessionCount(object sessionEnumerator)
    {
        try
        {
            var type = sessionEnumerator.GetType();
            var method = type.GetMethod("GetCount");
            if (method is null) return 0;
            var parameters = new object[] { 0 };
            method.Invoke(sessionEnumerator, parameters);
            return (int)parameters[0];
        }
        catch { return 0; }
    }

    private static object? GetSession(object sessionEnumerator, int index)
    {
        try
        {
            var type = sessionEnumerator.GetType();
            var method = type.GetMethod("GetSession", new[] { typeof(int), typeof(object).MakeByRefType() });
            if (method is null) return null;
            var parameters = new object[] { index, null };
            method.Invoke(sessionEnumerator, parameters);
            return parameters[1];
        }
        catch { return null; }
    }

    private static AudioSessionRecord? ReadSessionRecord(object sessionControl)
    {
        try
        {
            var type = sessionControl.GetType();

            uint processId = 0;
            try
            {
                var pidMethod = type.GetMethod("GetProcessId");
                if (pidMethod is not null)
                {
                    var pidParams = new object[] { 0u };
                    pidMethod.Invoke(sessionControl, pidParams);
                    processId = (uint)pidParams[0];
                }
            }
            catch { }

            string processName = "";
            try
            {
                var process = Process.GetProcessById((int)processId);
                processName = process.ProcessName;
            }
            catch { }

            float volume = 0f;
            bool muted = false;
            try
            {
                var simpleVolumeGuid = new Guid("87CE5495-588D-4376-A7B6-84C7E08E5B8C");
                var simpleObj = ActivateInterface(sessionControl, simpleVolumeGuid);
                if (simpleObj is not null)
                {
                    var svType = simpleObj.GetType();
                    try
                    {
                        var volMethod = svType.GetMethod("GetVolume");
                        if (volMethod is not null)
                        {
                            var volParams = new object[] { 0f };
                            volMethod.Invoke(simpleObj, volParams);
                            volume = (float)volParams[0];
                        }
                        var muteMethod = svType.GetMethod("GetMute");
                        if (muteMethod is not null)
                        {
                            var muteParams = new object[] { false };
                            muteMethod.Invoke(simpleObj, muteParams);
                            muted = (bool)muteParams[0];
                        }
                    }
                    catch { }
                    Marshal.FinalReleaseComObject(simpleObj);
                }
            }
            catch { }

            return new AudioSessionRecord(processName, (int)processId, "", volume, muted);
        }
        catch { return null; }
    }

    private static object? ActivateInterface(object comObject, Guid iid)
    {
        try
        {
            IntPtr unknownPtr = Marshal.GetIUnknownForObject(comObject);
            IntPtr ppv = IntPtr.Zero;
            int hr = Marshal.QueryInterface(unknownPtr, ref iid, out ppv);
            Marshal.Release(unknownPtr);
            if (hr != 0 || ppv == IntPtr.Zero) return null;
            return Marshal.GetObjectForIUnknown(ppv);
        }
        catch { return null; }
    }

    private static AudioOperationResult SetVolumeOnDeviceInternal(string deviceId, float scalar)
    {
        object? enumeratorObj = null;
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        IAudioEndpointVolume? volume = null;
        try
        {
            enumeratorObj = Activator.CreateInstance(typeof(MMDeviceEnumeratorClass));
            if (enumeratorObj is not IMMDeviceEnumerator enumInstance)
                return new AudioOperationResult(false, "énumérateur indisponible");
            enumerator = enumInstance;
            enumerator.GetDevice(deviceId, out device);
            if (device is null)
                return new AudioOperationResult(false, "périphérique introuvable");
            Guid volumeGuid = IidAudioEndpointVolume;
            device.Activate(ref volumeGuid, 23, IntPtr.Zero, out object volumeObj);
            volume = volumeObj as IAudioEndpointVolume;
            if (volume is null)
                return new AudioOperationResult(false, "activation IAudioEndpointVolume échouée");
            volume.SetMasterVolumeLevelScalar(scalar, Guid.Empty);
            return new AudioOperationResult(true, null);
        }
        catch (Exception ex)
        {
            return new AudioOperationResult(false, ex.Message);
        }
        finally
        {
            Release(volume); Release(device); Release(enumerator); Release(enumeratorObj);
        }
    }

    private static AudioOperationResult SetMutedOnDeviceInternal(string deviceId, bool muted)
    {
        object? enumeratorObj = null;
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        IAudioEndpointVolume? volume = null;
        try
        {
            enumeratorObj = Activator.CreateInstance(typeof(MMDeviceEnumeratorClass));
            if (enumeratorObj is not IMMDeviceEnumerator enumInstance)
                return new AudioOperationResult(false, "énumérateur indisponible");
            enumerator = enumInstance;
            enumerator.GetDevice(deviceId, out device);
            if (device is null)
                return new AudioOperationResult(false, "périphérique introuvable");
            Guid volumeGuid = IidAudioEndpointVolume;
            device.Activate(ref volumeGuid, 23, IntPtr.Zero, out object volumeObj);
            volume = volumeObj as IAudioEndpointVolume;
            if (volume is null)
                return new AudioOperationResult(false, "activation IAudioEndpointVolume échouée");
            volume.SetMute(muted, Guid.Empty);
            return new AudioOperationResult(true, null);
        }
        catch (Exception ex)
        {
            return new AudioOperationResult(false, ex.Message);
        }
        finally
        {
            Release(volume); Release(device); Release(enumerator); Release(enumeratorObj);
        }
    }

    private static AudioOperationResult SetCaptureVolumeInternal(float scalar)
    {
        object? enumeratorObj = null;
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        IAudioEndpointVolume? volume = null;
        try
        {
            enumeratorObj = Activator.CreateInstance(typeof(MMDeviceEnumeratorClass));
            if (enumeratorObj is not IMMDeviceEnumerator enumInstance)
                return new AudioOperationResult(false, "énumérateur indisponible");
            enumerator = enumInstance;
            int hr = enumerator.GetDefaultAudioEndpoint(1 /* eCapture */, 1 /* eMultimedia */, out device);
            if (hr != 0 || device is null)
                return new AudioOperationResult(false, "micro par défaut introuvable");
            Guid volumeGuid = IidAudioEndpointVolume;
            hr = device.Activate(ref volumeGuid, 23, IntPtr.Zero, out object volumeObj);
            volume = volumeObj as IAudioEndpointVolume;
            if (volume is null)
                return new AudioOperationResult(false, "activation IAudioEndpointVolume échouée");
            volume.SetMasterVolumeLevelScalar(scalar, Guid.Empty);
            return new AudioOperationResult(true, null);
        }
        catch (Exception ex)
        {
            return new AudioOperationResult(false, ex.Message);
        }
        finally
        {
            Release(volume); Release(device); Release(enumerator); Release(enumeratorObj);
        }
    }

    private static AudioOperationResult SetCaptureMutedInternal(bool muted)
    {
        object? enumeratorObj = null;
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        IAudioEndpointVolume? volume = null;
        try
        {
            enumeratorObj = Activator.CreateInstance(typeof(MMDeviceEnumeratorClass));
            if (enumeratorObj is not IMMDeviceEnumerator enumInstance)
                return new AudioOperationResult(false, "énumérateur indisponible");
            enumerator = enumInstance;
            int hr = enumerator.GetDefaultAudioEndpoint(1 /* eCapture */, 1 /* eMultimedia */, out device);
            if (hr != 0 || device is null)
                return new AudioOperationResult(false, "micro par défaut introuvable");
            Guid volumeGuid = IidAudioEndpointVolume;
            hr = device.Activate(ref volumeGuid, 23, IntPtr.Zero, out object volumeObj);
            volume = volumeObj as IAudioEndpointVolume;
            if (volume is null)
                return new AudioOperationResult(false, "activation IAudioEndpointVolume échouée");
            volume.SetMute(muted, Guid.Empty);
            return new AudioOperationResult(true, null);
        }
        catch (Exception ex)
        {
            return new AudioOperationResult(false, ex.Message);
        }
        finally
        {
            Release(volume); Release(device); Release(enumerator); Release(enumeratorObj);
        }
    }

    private static void Release(object? comObject)
    {
        if (comObject is null) return;
        try { Marshal.FinalReleaseComObject(comObject); } catch { /* déjà détaché */ }
    }

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref AudioPropVariant variant);
}
