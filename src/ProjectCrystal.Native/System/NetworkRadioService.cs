using System.Net.NetworkInformation;
using System.Net.Sockets;
using ProjectCrystal.Core.Diagnostics;
using ProjectCrystal.Core.Models;
using Windows.Devices.Radios;
using Windows.Networking.Connectivity;

namespace ProjectCrystal.Native.System;

public sealed class NetworkRadioService
{
    private readonly SemaphoreSlim _radioGate = new(1, 1);
    private DateTime _lastRadioQueryUtc = DateTime.MinValue;
    private bool _cachedHasWifi;
    private bool _cachedWifiEnabled;
    private BluetoothStatusInfo _cachedBluetooth = new(false, false, "Unavailable", 0);

    private async Task EnsureRadioCacheAsync()
    {
        if ((DateTime.UtcNow - _lastRadioQueryUtc).TotalSeconds < 20.0)
            return;

        await _radioGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if ((DateTime.UtcNow - _lastRadioQueryUtc).TotalSeconds < 20.0)
                return;

            var radios = await Radio.GetRadiosAsync().AsTask().ConfigureAwait(false);
            var wifiRadio = radios.FirstOrDefault(r => r.Kind == RadioKind.WiFi);
            _cachedHasWifi = wifiRadio != null;
            _cachedWifiEnabled = wifiRadio != null && wifiRadio.State == RadioState.On;

            var bt = radios.FirstOrDefault(r => r.Kind == RadioKind.Bluetooth);
            _cachedBluetooth = bt is null
                ? new BluetoothStatusInfo(false, false, "No Bluetooth Hardware", 0)
                : new BluetoothStatusInfo(true, bt.State == RadioState.On, bt.Name, 0);

            _lastRadioQueryUtc = DateTime.UtcNow;
        }
        catch (Exception ex)
        {
            CrystalLogger.Debug("Radio", $"Radio query failed: {ex.Message}");
        }
        finally
        {
            _radioGate.Release();
        }
    }

    public async Task<(NetworkStatusInfo Network, BluetoothStatusInfo Bluetooth)> GetCombinedStatusAsync()
    {
        var net = await GetNetworkStatusAsync().ConfigureAwait(false);
        var bt = await GetBluetoothStatusAsync().ConfigureAwait(false);
        return (net, bt);
    }

    public async Task<NetworkStatusInfo> GetNetworkStatusAsync()
    {
        try
        {
            var result = await Task.Run(() =>
            {
                bool isConnected = false;
                bool hasWifi = false;
                bool isWifiConnected = false;
                string activeName = "Disconnected";
                string connType = "Offline";
                string ip = "-";
                long speedMbps = 0;
                int signalPercent = 0;

                var interfaces = NetworkInterface.GetAllNetworkInterfaces()
                    .Where(n => n.NetworkInterfaceType != NetworkInterfaceType.Loopback
                             && n.NetworkInterfaceType != NetworkInterfaceType.Tunnel
                             && !n.Description.Contains("Virtual", StringComparison.OrdinalIgnoreCase)
                             && !n.Description.Contains("WAN Miniport", StringComparison.OrdinalIgnoreCase))
                    .ToArray();

                foreach (var ni in interfaces)
                {
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211)
                        hasWifi = true;
                }

                var active = interfaces.FirstOrDefault(n => n.OperationalStatus == OperationalStatus.Up);
                if (active != null)
                {
                    isConnected = true;
                    activeName = active.Name;
                    speedMbps = active.Speed > 0 ? active.Speed / 1_000_000 : 0;
                    connType = active.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? "Wi-Fi" : "Ethernet";
                    if (active.NetworkInterfaceType == NetworkInterfaceType.Wireless80211)
                        isWifiConnected = true;

                    var ipProps = active.GetIPProperties();
                    var v4 = ipProps.UnicastAddresses.FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork);
                    if (v4 != null) ip = v4.Address.ToString();
                }

                try
                {
                    var profile = NetworkInformation.GetInternetConnectionProfile();
                    if (profile != null)
                    {
                        activeName = profile.ProfileName ?? activeName;
                        if (profile.IsWlanConnectionProfile)
                        {
                            hasWifi = true;
                            isWifiConnected = true;
                            byte? bars = profile.GetSignalBars();
                            if (bars.HasValue) signalPercent = Math.Clamp(bars.Value * 20, 0, 100);
                        }
                    }
                }
                catch { }

                return (isConnected, hasWifi, isWifiConnected, activeName, connType, ip, speedMbps, signalPercent);
            }).ConfigureAwait(false);

            await EnsureRadioCacheAsync().ConfigureAwait(false);
            bool finalHasWifi = result.hasWifi || _cachedHasWifi;
            bool finalWifiEnabled = _cachedHasWifi && _cachedWifiEnabled;
            return new NetworkStatusInfo(
                result.isConnected,
                finalHasWifi,
                result.isWifiConnected,
                finalWifiEnabled,
                result.activeName,
                result.connType,
                result.ip,
                result.speedMbps,
                result.signalPercent);
        }
        catch (Exception ex)
        {
            CrystalLogger.Debug("Network", $"GetNetworkStatusAsync error: {ex.Message}");
            return new NetworkStatusInfo(false, false, false, false, "Disconnected", "Offline", "-", 0, 0);
        }
    }

    public async Task<bool> SetWifiEnabledAsync(bool enable)
    {
        try
        {
            var access = await Radio.RequestAccessAsync();
            if (access != RadioAccessStatus.Allowed) return false;
            var radios = await Radio.GetRadiosAsync();
            var wifi = radios.FirstOrDefault(r => r.Kind == RadioKind.WiFi);
            if (wifi is null) return false;
            var result = await wifi.SetStateAsync(enable ? RadioState.On : RadioState.Off);
            _lastRadioQueryUtc = DateTime.MinValue;
            return result == RadioAccessStatus.Allowed;
        }
        catch (Exception ex)
        {
            CrystalLogger.Warn("Network", $"SetWifiEnabledAsync failed: {ex.Message}");
            return false;
        }
    }

    public async Task<BluetoothStatusInfo> GetBluetoothStatusAsync()
    {
        await EnsureRadioCacheAsync().ConfigureAwait(false);
        return _cachedBluetooth;
    }

    public async Task<bool> SetBluetoothEnabledAsync(bool enable)
    {
        try
        {
            var access = await Radio.RequestAccessAsync();
            if (access != RadioAccessStatus.Allowed) return false;
            var radios = await Radio.GetRadiosAsync();
            var bt = radios.FirstOrDefault(r => r.Kind == RadioKind.Bluetooth);
            if (bt is null) return false;
            var res = await bt.SetStateAsync(enable ? RadioState.On : RadioState.Off);
            _lastRadioQueryUtc = DateTime.MinValue;
            return res == RadioAccessStatus.Allowed;
        }
        catch (Exception ex)
        {
            CrystalLogger.Warn("Bluetooth", $"SetBluetoothEnabledAsync failed: {ex.Message}");
            return false;
        }
    }
}
