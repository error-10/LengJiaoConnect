using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using LengJiaoConnect.Models;
using LengJiaoConnect.Services;

namespace LengJiaoConnect;

public partial class MainWindow
{
    private bool _devicePopoverOpen;

    public sealed record MdnsEndpoint(string Name, string Type, string Host, int Port)
    {
        public string Address => $"{Host}:{Port}";
        public string KindText => Type.Contains("_adb-tls-connect", StringComparison.OrdinalIgnoreCase)
            ? "无线调试"
            : "无线 ADB";
    }

    // ───────────────────────── 设备浮层 ─────────────────────────

    private void BtnDevicePill_Click(object? sender, PointerPressedEventArgs e)
    {
        e.Handled = true;
        ToggleDevicePopover(!_devicePopoverOpen);
    }

    private void CloseDevicePopover(object? sender, PointerPressedEventArgs e) => ToggleDevicePopover(false);

    private void ToggleDevicePopover(bool open)
    {
        _devicePopoverOpen = open;
        DevicePopoverHost.IsVisible = open;
        if (!open)
        {
            PanelPopoverPair.IsVisible = false;
            TxtPopoverPairStatus.Text = "";
            TxtPopoverStatus.Text = "";
            return;
        }

        TxtPopoverStatus.Text = "";
        BtnPopoverConnect.IsEnabled = true;
        UpdateReconnectLastChip();
        AnimateIn(DevicePopover, -6, 180);
        _ = LoadDevicePopoverAsync();
    }

    private void UpdateReconnectLastChip()
    {
        var last = _settings.LastEndpoint?.Trim() ?? "";
        var show = last.Length > 0 && !string.Equals(last, _serial, StringComparison.OrdinalIgnoreCase);
        BtnPopoverReconnectLast.IsVisible = show;
        if (show) TxtPopoverReconnectLast.Text = "重连上次：" + last;
    }

    private async Task LoadDevicePopoverAsync()
    {
        try
        {
            var devices = await Adb.GetDevicesAsync();
            var list = devices.Where(d => d.State != DeviceState.Unknown).ToList();
            foreach (var d in list) d.IsCurrent = d.Serial == _serial;

            ListPopoverDevices.ItemsSource = list;
            ScrollPopoverDevices.IsVisible = list.Count > 0;
            TxtPopoverEmpty.IsVisible = list.Count == 0;
            TxtPopoverHint.Text = list.Count == 0
                ? "未发现设备，请连接 USB 或输入 IP 地址"
                : $"共 {list.Count} 台设备，点击切换";
            UpdateReconnectLastChip();

            // 无论当前是否已连 USB，都异步扫描局域网 mDNS 无线调试设备，方便随时切无线
            var endpoints = await DiscoverEndpointsAsync();
            var connectable = endpoints
                .Where(x =>
                    x.Type.Contains("_adb-tls-connect", StringComparison.OrdinalIgnoreCase) ||
                    x.Type.Contains("_adb._tcp", StringComparison.OrdinalIgnoreCase))
                .Where(x => !list.Any(d => d.Serial == x.Address && d.IsOnline))
                .GroupBy(x => x.Address)
                .Select(g => g.First())
                .ToList();

            ListMdnsDevices.ItemsSource = connectable;
            PanelMdnsFound.IsVisible = connectable.Count > 0;

            if (list.Count == 0 && connectable.Count > 0 && string.IsNullOrWhiteSpace(TxtPopoverIp.Text))
            {
                var first = connectable[0];
                TxtPopoverIp.Text = first.Host;
                TxtPopoverPort.Text = first.Port.ToString();
                TxtPopoverHint.Text = $"发现无线调试设备 {first.Address}，点击直连";
            }
        }
        catch (Exception ex)
        {
            Log.Warn("读取设备失败：" + ex.Message);
        }
    }

    private async void BtnPopoverRefresh_Click(object? sender, RoutedEventArgs e)
    {
        BtnPopoverRefresh.IsEnabled = false;
        try
        {
            await LoadDevicePopoverAsync();
        }
        finally
        {
            BtnPopoverRefresh.IsEnabled = true;
        }
    }

    private async void PopoverDevice_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: DeviceInfo device }) return;

        ToggleDevicePopover(false);
        if (device.Serial == _serial) return;

        if (!device.IsOnline)
        {
            Toast($"{device.DisplayName} 当前{device.StateText}", true);
            return;
        }

        await SetActiveDeviceAsync(device);
        Toast("已切换到 " + device.DisplayName, success: true);
    }

    private async void PopoverMdns_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: MdnsEndpoint ep }) return;
        TxtPopoverIp.Text = ep.Host;
        TxtPopoverPort.Text = ep.Port.ToString();
        await ConnectWirelessEndpointAsync(ep.Address);
    }

    private async void BtnPopoverReconnectLast_Click(object? sender, RoutedEventArgs e)
    {
        var endpoint = _settings.LastEndpoint?.Trim() ?? "";
        if (endpoint.Length == 0) return;
        await ConnectWirelessEndpointAsync(endpoint);
    }

    private async void BtnPopoverConnect_Click(object? sender, RoutedEventArgs e)
    {
        var ip = TxtPopoverIp.Text?.Trim() ?? "";
        var port = TxtPopoverPort.Text?.Trim() ?? "";

        if (ip.Length == 0)
        {
            TxtPopoverStatus.Text = "请先输入手机 IP";
            TxtPopoverIp.Focus();
            return;
        }

        // 支持在 IP 输入框直接粘贴 ip:port
        if (port.Length == 0 && ip.Contains(':'))
        {
            var idx = ip.LastIndexOf(':');
            port = ip[(idx + 1)..].Trim();
            ip = ip[..idx].Trim();
            TxtPopoverIp.Text = ip;
            TxtPopoverPort.Text = port;
        }

        if (port.Length == 0)
        {
            TxtPopoverStatus.Text = "端口不能为空，请填写手机「无线调试」页面显示的端口（传统 adb tcpip 模式为 5555）";
            TxtPopoverPort.Focus();
            return;
        }

        await ConnectWirelessEndpointAsync($"{ip}:{port}");
    }

    private async Task ConnectWirelessEndpointAsync(string endpoint)
    {
        BtnPopoverConnect.IsEnabled = false;
        BtnPopoverReconnectLast.IsEnabled = false;
        TxtPopoverStatus.Text = "正在连接 " + endpoint + "…";
        _suppressAutoReconnect = false;

        try
        {
            var r = await Adb.ConnectAsync(endpoint);
            var text = r.Best;
            TxtPopoverStatus.Text = text;

            if (!IsConnectedText(text)) return;

            _settings.LastEndpoint = endpoint;
            SettingsStore.Save();
            UpdateLastEndpointUi();

            await LoadDevicePopoverAsync();
            var target = (ListPopoverDevices.ItemsSource as IEnumerable<DeviceInfo>)?
                .FirstOrDefault(d => d.Serial == endpoint && d.IsOnline);
            if (target is null) return;

            await SetActiveDeviceAsync(target);
            ToggleDevicePopover(false);
            Toast("已连接 " + endpoint, success: true);
        }
        catch (Exception ex)
        {
            TxtPopoverStatus.Text = "连接失败：" + ex.Message;
            Log.Warn("无线连接失败：" + ex);
        }
        finally
        {
            BtnPopoverConnect.IsEnabled = true;
            BtnPopoverReconnectLast.IsEnabled = true;
        }
    }

    // ───────────────────────── 首次配对（Android 11+） ─────────────────────────

    private async void BtnPopoverPairToggle_Click(object? sender, RoutedEventArgs e)
    {
        PanelPopoverPair.IsVisible = !PanelPopoverPair.IsVisible;
        if (!PanelPopoverPair.IsVisible) return;

        TxtPopoverPairStatus.Text = "";

        var ip = TxtPopoverIp.Text?.Trim() ?? "";
        if (ip.Length == 0) ip = await GetDeviceWlanIpAsync();
        if (ip.Length > 0 && string.IsNullOrWhiteSpace(TxtPopoverPairIp.Text)) TxtPopoverPairIp.Text = ip;

        // 手机端配对弹窗开启时，mDNS 会广播 _adb-tls-pairing，可自动预填地址与端口
        var endpoints = await DiscoverEndpointsAsync();
        var pairing = endpoints.FirstOrDefault(x => x.Type.Contains("_adb-tls-pairing", StringComparison.OrdinalIgnoreCase));
        if (pairing is null) return;

        TxtPopoverPairIp.Text = pairing.Host;
        TxtPopoverPairPort.Text = pairing.Port.ToString();
        TxtPopoverPairStatus.Text = "已自动填入配对地址，请输入手机端显示的 6 位配对码";
    }

    private async void BtnPopoverPairGo_Click(object? sender, RoutedEventArgs e)
    {
        var ip = (TxtPopoverPairIp.Text ?? "").Trim();
        var port = (TxtPopoverPairPort.Text ?? "").Trim();
        var code = (TxtPopoverPairCode.Text ?? "").Trim();

        if (ip.Length == 0 || port.Length == 0 || code.Length == 0)
        {
            TxtPopoverPairStatus.Text = "请完整填写 IP、配对端口与配对码";
            return;
        }

        BtnPopoverPairGo.IsEnabled = false;
        try
        {
            var ok = await PairAndConnectAsync(ip, port, code, s => TxtPopoverPairStatus.Text = s);
            if (!ok) return;

            await LoadDevicePopoverAsync();
            var target = (ListPopoverDevices.ItemsSource as IEnumerable<DeviceInfo>)?
                .FirstOrDefault(d => d.IsOnline && d.Serial.StartsWith(ip + ":", StringComparison.Ordinal));
            if (target is null) return;

            await SetActiveDeviceAsync(target);
            ToggleDevicePopover(false);
            Toast("已连接 " + target.Serial, success: true);
        }
        finally
        {
            BtnPopoverPairGo.IsEnabled = true;
        }
    }

    private async Task<bool> PairAndConnectAsync(string ip, string pairPort, string code, Action<string> status)
    {
        status("正在配对…");
        var pair = await Adb.PairAsync(ip, pairPort, code);
        var pairText = pair.Best;

        var paired = pairText.Contains("Successfully paired", StringComparison.OrdinalIgnoreCase)
                     || pairText.Contains("already paired", StringComparison.OrdinalIgnoreCase);
        if (!paired)
        {
            status(FriendlyPairError(pairText));
            return false;
        }

        status("配对成功，正在探测连接端口…");

        var connectPort = await DiscoverConnectPortAsync(ip);
        if (connectPort is null)
        {
            TxtPopoverIp.Text = ip;
            TxtPopoverPort.Text = "";
            TxtPopoverPort.Focus();
            status("配对成功。请打开手机「无线调试」页面，将上方「IP 地址和端口」中的端口填入「无线连接」后点击连接（配对端口与连接端口不同）");
            return false;
        }

        var endpoint = $"{ip}:{connectPort}";

        var existing = await Adb.GetDevicesAsync();
        foreach (var stale in existing.Where(d => d.Serial.StartsWith(ip + ":", StringComparison.Ordinal) && d.Serial != endpoint))
        {
            await Adb.DisconnectAsync(stale.Serial);
        }
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var r = await Adb.ConnectAsync(endpoint);
            if (IsConnectedText(r.Best))
            {
                _settings.LastEndpoint = endpoint;
                SettingsStore.Save();
                UpdateLastEndpointUi();
                TxtPopoverIp.Text = ip;
                TxtPopoverPort.Text = connectPort.Value.ToString();
                status("已连接 " + endpoint);
                return true;
            }

            if (attempt < 2) await Task.Delay(1200);
        }

        status($"配对成功，但连接 {endpoint} 失败，请核对手机「无线调试」页面的端口后重试");
        return false;
    }

    private static bool IsConnectedText(string text) =>
        text.Contains("connected to", StringComparison.OrdinalIgnoreCase) &&
        !text.Contains("cannot", StringComparison.OrdinalIgnoreCase) &&
        !text.Contains("failed", StringComparison.OrdinalIgnoreCase);

    private static string FriendlyPairError(string text)
    {
        if (text.Contains("Wrong password", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Incorrect", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("failed to authenticate", StringComparison.OrdinalIgnoreCase))
        {
            return "配对码无效，请输入手机当前显示的 6 位数字（关闭配对窗口后配对码会失效）";
        }

        if (text.Contains("Connection refused", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("failed to connect", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("No route", StringComparison.OrdinalIgnoreCase))
        {
            return "无法连接配对端口，请确认手机与电脑处于同一 Wi-Fi，且「使用配对码配对设备」窗口保持开启";
        }

        if (text.Contains("timed out", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("protocol fault", StringComparison.OrdinalIgnoreCase))
        {
            return "配对超时，请重新打开手机配对窗口后重试";
        }

        return "配对失败：" + text;
    }

    private static async Task<int?> DiscoverConnectPortAsync(string ip)
    {
        for (var attempt = 0; attempt < 4; attempt++)
        {
            var list = await DiscoverEndpointsAsync();
            var hit = list.FirstOrDefault(x => x.Host == ip &&
                (x.Type.Contains("_adb-tls-connect", StringComparison.OrdinalIgnoreCase) ||
                 x.Type.Contains("_adb._tcp", StringComparison.OrdinalIgnoreCase)));
            if (hit is not null) return hit.Port;
            if (attempt < 3) await Task.Delay(700);
        }

        return null;
    }

    private static async Task<List<MdnsEndpoint>> DiscoverEndpointsAsync()
    {
        var list = new List<MdnsEndpoint>();
        try
        {
            var r = await Adb.RunAsync(new[] { "mdns", "services" }, 6000);
            foreach (var raw in r.StdOut.Split('\n'))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("List of", StringComparison.OrdinalIgnoreCase)) continue;

                var parts = line.Split('\t', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 3) continue;

                var hostPort = parts[^1];
                var colon = hostPort.LastIndexOf(':');
                if (colon <= 0 || !int.TryParse(hostPort[(colon + 1)..], out var port)) continue;

                list.Add(new MdnsEndpoint(parts[0], parts[1], hostPort[..colon], port));
            }
        }
        catch (Exception ex)
        {
            Log.Warn("mDNS 探测失败：" + ex.Message);
        }

        return list;
    }
}
