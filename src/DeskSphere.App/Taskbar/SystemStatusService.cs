using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace DeskSphere.App.Taskbar;

/// <summary>Instantané batterie (GetSystemPowerStatus) pour le flyout intégré.</summary>
public sealed record BatterySnapshot(bool HasBattery, int Percent, bool IsCharging, bool OnAcPower, TimeSpan? EstimatedRemaining);

/// <summary>Instantané réseau pour le flyout intégré (adaptateur actif, IP, SSID Wi-Fi).</summary>
public sealed record NetworkSnapshot(bool Connected, string? Ssid, IReadOnlyList<string> Lines);

/// <summary>Données système des flyouts tray intégrés : batterie et réseau, sans dépendance WinRT.</summary>
public static class SystemStatusService
{
    public static BatterySnapshot? GetBattery()
    {
        var status = new SystemPowerStatus();
        if (!GetSystemPowerStatus(ref status)) return null;
        bool hasBattery = status.BatteryFlag != 255; // 255 = pas de batterie
        int percent = status.BatteryLifePercent == 255 ? -1 : status.BatteryLifePercent;
        bool charging = hasBattery && status.BatteryFlag != 128 && (status.BatteryFlag & 8) != 0;
        TimeSpan? remaining = null;
        if (hasBattery && status.ACLineStatus != 1 && status.BatteryLifeTime != 0xFFFFFFFF)
        {
            remaining = TimeSpan.FromSeconds(status.BatteryLifeTime);
        }
        return new BatterySnapshot(hasBattery, percent, charging, status.ACLineStatus == 1, remaining);
    }

    public static NetworkSnapshot GetNetwork()
    {
        var lines = new List<string>();
        string? ssid = null;
        bool connected = false;
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                if (nic.OperationalStatus != OperationalStatus.Up) continue;

                var ipProps = nic.GetIPProperties();
                var ipv4 = ipProps.UnicastAddresses
                    .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
                    .Select(a => a.Address.ToString())
                    .ToList();
                bool hasGateway = ipProps.GatewayAddresses.Count > 0;
                if (ipv4.Count == 0 && !hasGateway) continue;

                connected = true;
                if (nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211)
                    ssid ??= QueryWifiSsid();

                lines.Add(nic.Description);
                foreach (string address in ipv4) lines.Add(address);
            }
        }
        catch { /* réseau indisponible : snapshot vide = non connecté */ }
        return new NetworkSnapshot(connected, ssid, lines);
    }

    /// <summary>SSID courant via « netsh wlan show interfaces » (libellé localisé, on ne garde que la valeur).</summary>
    private static string? QueryWifiSsid()
    {
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = "netsh",
                Arguments = "wlan show interfaces",
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var process = Process.Start(startInfo);
            if (process is null) return null;
            string output = process.StandardOutput.ReadToEnd();
            process.WaitForExit(1500);
            // « SSID : MonRéseau » mais pas « BSSID : … ».
            var match = Regex.Match(output, @"(?m)^\s*SSID\s*:\s*(.+?)\s*$");
            return match.Success && match.Groups[1].Value.Length > 0 ? match.Groups[1].Value : null;
        }
        catch { return null; }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct SystemPowerStatus
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemBatterySaverStatus;
        public uint BatteryLifeTime;
        public uint BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemPowerStatus(ref SystemPowerStatus status);
}
