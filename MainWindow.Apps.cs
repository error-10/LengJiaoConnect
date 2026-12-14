using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using LengJiaoConnect.Models;
using LengJiaoConnect.Services;

namespace LengJiaoConnect;

public partial class MainWindow
{
    private readonly List<AppInfo> _tempApps = new();
    private readonly object _tempAppsGate = new();
    private readonly Dictionary<string, int> _launchCounts = new();
    private DispatcherTimer? _searchTimer;
    private string _searchText = "";

    private static string RecentFilePath => Path.Combine(SettingsStore.DirectoryPath, "recent-apps.json");

    private static string AppsCachePathFor(string serial) =>
        Path.Combine(SettingsStore.DirectoryPath, "cache", "apps-" + SafeSerial(serial) + ".json");

    private static string SafeSerial(string serial) =>
        string.IsNullOrWhiteSpace(serial) ? "default" : new string(serial.Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray());

    /// <summary>优先加载本地缓存以避免首屏空白，后台同步完成后自动覆盖。</summary>
    public async Task LoadAppsCacheAsync(int epoch)
    {
        var serial = _serial;
        if (string.IsNullOrEmpty(serial)) return;

        var path = AppsCachePathFor(serial);
        if (!File.Exists(path)) return;

        List<AppInfo>? cached;
        try
        {
            cached = JsonSerializer.Deserialize<List<AppInfo>>(await File.ReadAllTextAsync(path));
        }
        catch (Exception ex)
        {
            Log.Warn("读取应用缓存失败：" + ex.Message);
            return;
        }
        if (cached is null || cached.Count == 0) return;

        var countsSnapshot = new Dictionary<string, int>(_launchCounts, StringComparer.Ordinal);
        var ordered = await Task.Run(() =>
        {
            foreach (var app in cached)
            {
                app.Icon = DecodeIcon(app.IconBase64);
                app.LaunchCount = countsSnapshot.TryGetValue(app.PackageName, out var n) ? n : 0;
            }
            return cached
                .OrderByDescending(a => a.LaunchCount)
                .ThenBy(a => a.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        });

        if (_deviceEpoch != epoch || !string.Equals(serial, _serial, StringComparison.Ordinal))
        {
            foreach (var app in ordered) app.DisposeIcon();
            return;
        }

        ReplaceApps(ordered);
    }

    private static void SaveAppsCacheAsync(string serial, List<AppInfo> source)
    {
        if (string.IsNullOrWhiteSpace(serial)) return;
        var snapshot = source.Select(a => new AppInfo
        {
            PackageName = a.PackageName,
            AppName = a.AppName,
            IconBase64 = a.IconBase64,
            LaunchCount = a.LaunchCount
        }).ToList();

        _ = Task.Run(() =>
        {
            try
            {
                var path = AppsCachePathFor(serial);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var tmp = path + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(snapshot));
                File.Move(tmp, path, true);
            }
            catch (Exception ex)
            {
                Log.Warn("写应用缓存失败：" + ex.Message);
            }
        });
    }

    private void OnAppReceived(string package, string name, string icon)
    {
        lock (_tempAppsGate)
        {
            if (_tempApps.Any(a => a.PackageName == package)) return;
            _tempApps.Add(new AppInfo { PackageName = package, AppName = name, IconBase64 = icon });
        }
    }

    private void OnAppsCompleted(int count)
    {
        var epoch = _deviceEpoch;
        var serial = _serial;
        Dispatcher.UIThread.Post(async () => await ApplyAppsAsync(serial, epoch));
    }

    private async Task ApplyAppsAsync(string serial, int epoch)
    {
        List<AppInfo> snapshot;
        lock (_tempAppsGate)
        {
            snapshot = _tempApps.ToList();
            _tempApps.Clear();
        }

        if (_deviceEpoch != epoch || !string.Equals(serial, _serial, StringComparison.Ordinal))
            return;

        if (snapshot.Count == 0)
        {
            TxtAppsCount.Text = "0 个应用";
            PanelAppsEmpty.IsVisible = true;
            return;
        }

        var countsSnapshot = new Dictionary<string, int>(_launchCounts, StringComparer.Ordinal);
        var ordered = await Task.Run(() =>
        {
            foreach (var app in snapshot)
            {
                app.Icon = DecodeIcon(app.IconBase64);
                app.LaunchCount = countsSnapshot.TryGetValue(app.PackageName, out var n) ? n : 0;
            }
            return snapshot
                .OrderByDescending(a => a.LaunchCount)
                .ThenBy(a => a.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        });

        if (_deviceEpoch != epoch || !string.Equals(serial, _serial, StringComparison.Ordinal))
        {
            foreach (var app in ordered) app.DisposeIcon();
            return;
        }

        ReplaceApps(ordered);
        SaveAppsCacheAsync(serial, ordered);
    }

    private void ReplaceApps(List<AppInfo> ordered)
    {
        foreach (var old in _apps) old.DisposeIcon();
        _apps.Clear();
        foreach (var app in ordered) _apps.Add(app);

        ApplyAppFilter();
        RebuildRecent();
    }

    private static IImage? DecodeIcon(string base64)
    {
        if (string.IsNullOrWhiteSpace(base64)) return null;
        try
        {
            var bytes = Convert.FromBase64String(base64);
            using var ms = new MemoryStream(bytes);
            return new Bitmap(ms);
        }
        catch
        {
            return null;
        }
    }

    private int LaunchCount(string package) => _launchCounts.TryGetValue(package, out var n) ? n : 0;

    private void ApplyAppFilter()
    {
        var keyword = _searchText.Trim();
        var view = string.IsNullOrEmpty(keyword)
            ? _apps.ToList()
            : _apps.Where(a => a.DisplayName.Contains(keyword, StringComparison.CurrentCultureIgnoreCase) ||
                               a.PackageName.Contains(keyword, StringComparison.OrdinalIgnoreCase)).ToList();

        // 始终维护已绑定的 _visibleApps，不替换 ListApps.ItemsSource
        _visibleApps.Clear();
        foreach (var item in view) _visibleApps.Add(item);

        TxtAppsCount.Text = string.IsNullOrEmpty(keyword)
            ? _apps.Count + " 个应用"
            : view.Count + " / " + _apps.Count + " 个应用";
        PanelAppsEmpty.IsVisible = view.Count == 0;
        BtnClearAppSearch.IsVisible = !string.IsNullOrEmpty(_searchText);
    }

    private void TxtAppSearch_TextChanged(object? sender, TextChangedEventArgs e)
    {
        _searchText = TxtAppSearch.Text ?? "";
        BtnClearAppSearch.IsVisible = !string.IsNullOrEmpty(_searchText);
        _searchTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(140) };
        _searchTimer.Stop();
        _searchTimer.Tick -= SearchTimerTick;
        _searchTimer.Tick += SearchTimerTick;
        _searchTimer.Start();
    }

    private void BtnClearAppSearch_Click(object? sender, RoutedEventArgs e)
    {
        TxtAppSearch.Text = "";
        _searchText = "";
        ApplyAppFilter();
    }

    private void SearchTimerTick(object? sender, EventArgs e)
    {
        _searchTimer?.Stop();
        ApplyAppFilter();
    }

    private async void BtnRefreshApps_Click(object? sender, RoutedEventArgs e)
    {
        if (_helper is not { IsConnected: true }) { Toast("高级互联未连接，请先在设置页安装并连接助手", true); return; }
        await RequestAppsAsync();
        Toast("正在同步应用列表…");
    }

    private async void AppTile_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: AppInfo app })
            await LaunchAppAsync(app);
    }

    private async void RecentApp_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: AppInfo app })
            await LaunchAppAsync(app);
    }

    private static AppInfo? AppFromMenu(object? sender) =>
        sender is MenuItem { DataContext: AppInfo app } ? app : null;

    private async void MenuAppLaunch_Click(object? sender, RoutedEventArgs e)
    {
        if (AppFromMenu(sender) is { } app) await LaunchAppAsync(app);
    }

    private async void MenuAppCopyPackage_Click(object? sender, RoutedEventArgs e)
    {
        if (AppFromMenu(sender) is not { } app || Clipboard is null) return;
        try
        {
            _lastClip = app.PackageName;
            await Clipboard.SetTextAsync(app.PackageName);
            Toast("已复制包名 " + app.PackageName, success: true);
        }
        catch (Exception ex) { Log.Warn("复制包名失败：" + ex.Message); }
    }

    private async void MenuAppDetails_Click(object? sender, RoutedEventArgs e)
    {
        if (AppFromMenu(sender) is not { } app) return;
        if (string.IsNullOrEmpty(_serial)) { Toast("请先连接设备", true); return; }

        Busy("正在读取应用详情…", true);
        try
        {
            var dump = await Adb.ShellTextAsync(_serial, $"dumpsys package {Adb.Quote(app.PackageName)} | grep -E 'versionName|versionCode|codePath|flags='", 10000);
            var apkPath = await Adb.ShellTextAsync(_serial, $"pm path {Adb.Quote(app.PackageName)}", 8000);
            var firstApk = apkPath.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(l => l.Trim())
                .FirstOrDefault(l => l.StartsWith("package:", StringComparison.Ordinal))?["package:".Length..] ?? "";

            var sizeText = "未知";
            if (!string.IsNullOrEmpty(firstApk))
            {
                var stat = await Adb.ShellTextAsync(_serial, $"stat -c %s {Adb.Quote(firstApk)} 2>/dev/null || ls -l {Adb.Quote(firstApk)}", 6000);
                if (long.TryParse(stat.Trim(), out var bytes) && bytes > 0)
                    sizeText = AndroidFile.FormatSize(bytes);
            }

            var verName = System.Text.RegularExpressions.Regex.Match(dump, @"versionName=([^\s]+)");
            var verCode = System.Text.RegularExpressions.Regex.Match(dump, @"versionCode=(\d+)");
            var isSystem = dump.Contains("SYSTEM", StringComparison.OrdinalIgnoreCase)
                           || firstApk.StartsWith("/system/", StringComparison.Ordinal)
                           || firstApk.StartsWith("/product/", StringComparison.Ordinal)
                           || firstApk.StartsWith("/vendor/", StringComparison.Ordinal);

            var body =
                $"应用名称：{app.DisplayName}\n" +
                $"包名：{app.PackageName}\n" +
                $"版本：{(verName.Success ? verName.Groups[1].Value : "未知")}{(verCode.Success ? $"（{verCode.Groups[1].Value}）" : "")}\n" +
                $"类型：{(isSystem ? "系统应用" : "用户应用")}\n" +
                $"安装包大小：{sizeText}\n" +
                $"安装路径：{(string.IsNullOrEmpty(firstApk) ? "未知" : firstApk)}\n" +
                $"本地启动次数：{app.LaunchCount} 次";

            var pkg = app.PackageName;
            var serial = _serial;
            ShowInfo("应用详情", body, "在手机端打开应用信息", () =>
            {
                _ = Adb.ShellAsync(serial, $"am start -a android.settings.APPLICATION_DETAILS_SETTINGS -d package:{pkg}");
            });
        }
        catch (Exception ex)
        {
            Toast("读取应用详情失败：" + ex.Message, true);
        }
        finally { Busy("", false); }
    }

    private async void MenuAppForceStop_Click(object? sender, RoutedEventArgs e)
    {
        if (AppFromMenu(sender) is not { } app) return;
        if (string.IsNullOrEmpty(_serial)) { Toast("请先连接设备", true); return; }

        var r = await Adb.ShellAsync(_serial, $"am force-stop {Adb.Quote(app.PackageName)}", 8000);
        Toast(r.Ok ? $"已强制停止 {app.DisplayName}" : "强制停止失败：" + r.Best, !r.Ok, r.Ok);
    }

    private async void MenuAppClearData_Click(object? sender, RoutedEventArgs e)
    {
        if (AppFromMenu(sender) is not { } app) return;
        if (string.IsNullOrEmpty(_serial)) { Toast("请先连接设备", true); return; }
        if (!await ConfirmAsync("清空应用数据", $"确定清空「{app.DisplayName}」的全部本地数据与缓存？此操作不可恢复。", "清空", "取消")) return;

        Busy($"正在清空 {app.DisplayName} 数据…", true);
        try
        {
            var r = await Adb.ShellAsync(_serial, $"pm clear {Adb.Quote(app.PackageName)}", 15000);
            var ok = r.Ok && r.All.Contains("Success", StringComparison.OrdinalIgnoreCase);
            Toast(ok ? $"已清空 {app.DisplayName} 数据" : "清空失败：" + r.Best, !ok, ok);
        }
        finally { Busy("", false); }
    }

    private async void MenuAppUninstall_Click(object? sender, RoutedEventArgs e)
    {
        if (AppFromMenu(sender) is not { } app) return;
        if (string.IsNullOrEmpty(_serial)) { Toast("请先连接设备", true); return; }
        if (!await ConfirmAsync("卸载应用", $"确定从手机卸载「{app.DisplayName}」（{app.PackageName}）？", "卸载", "取消")) return;

        Busy($"正在卸载 {app.DisplayName}…", true);
        try
        {
            var r = await Adb.RunAsync(new[] { "-s", _serial, "uninstall", app.PackageName }, 60000);
            var ok = r.Ok && r.All.Contains("Success", StringComparison.OrdinalIgnoreCase);
            if (ok)
            {
                app.DisposeIcon();
                _apps.Remove(app);
                ApplyAppFilter();
                RebuildRecent();
                SaveAppsCacheAsync(_serial, _apps.ToList());
                Toast($"已卸载 {app.DisplayName}", success: true);
            }
            else
            {
                var detail = r.All.Contains("DELETE_FAILED_INTERNAL_ERROR", StringComparison.OrdinalIgnoreCase)
                             || r.All.Contains("DELETE_FAILED_DEVICE_POLICY_MANAGER", StringComparison.OrdinalIgnoreCase)
                    ? "该应用可能为系统预装或受设备策略保护，无法直接卸载"
                    : r.Best;
                Toast("卸载失败：" + detail, true);
            }
        }
        finally { Busy("", false); }
    }

    private async Task LaunchAppAsync(AppInfo app)
    {
        if (string.IsNullOrEmpty(_serial)) { Toast("请先连接设备", true); return; }
        try
        {
            var r = await Adb.ShellAsync(_serial, $"monkey -p {Adb.Quote(app.PackageName)} -c android.intent.category.LAUNCHER 1", 15000);
            if (!r.Ok || r.All.Contains("No activities found", StringComparison.OrdinalIgnoreCase)
                      || r.All.Contains("monkey aborted", StringComparison.OrdinalIgnoreCase))
            {
                Toast($"无法启动 {app.DisplayName}（该应用没有可启动界面或已卸载）", true);
                return;
            }

            _launchCounts[app.PackageName] = LaunchCount(app.PackageName) + 1;
            app.LaunchCount = LaunchCount(app.PackageName);
            SaveLaunchCounts();
            RebuildRecent();

            // 点击应用图标时启动手机端应用并拉起投屏
            if (!_scrcpy.IsRunning(_serial))
            {
                var casted = await _scrcpy.StartAsync(_serial, _settings);
                Toast(casted ? $"已启动 {app.DisplayName}，正在投屏" : $"已启动 {app.DisplayName}，但投屏启动失败", !casted, casted);
            }
            else
            {
                Toast("已在手机端启动 " + app.DisplayName, success: true);
            }
        }
        catch (Exception ex)
        {
            Toast("启动失败：" + ex.Message, true);
        }
    }

    private void RebuildRecent()
    {
        var top = _apps.Where(a => a.LaunchCount > 0)
            .OrderByDescending(a => a.LaunchCount)
            .Take(8)
            .ToList();

        _recent.Clear();
        foreach (var app in top) _recent.Add(app);
        ListRecent.IsVisible = _recent.Count > 0;
        TxtRecentLabel.IsVisible = _recent.Count > 0;
    }

    private void LoadLaunchCounts()
    {
        try
        {
            if (!File.Exists(RecentFilePath)) return;
            var dict = JsonSerializer.Deserialize<Dictionary<string, int>>(File.ReadAllText(RecentFilePath));
            if (dict == null) return;
            _launchCounts.Clear();
            foreach (var kv in dict) _launchCounts[kv.Key] = kv.Value;
        }
        catch (Exception ex)
        {
            Log.Warn("读取常用应用失败：" + ex.Message);
        }
    }

    private void SaveLaunchCounts()
    {
        try
        {
            Directory.CreateDirectory(SettingsStore.DirectoryPath);
            var tmp = RecentFilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_launchCounts));
            File.Move(tmp, RecentFilePath, true);
        }
        catch (Exception ex)
        {
            Log.Warn("保存常用应用失败：" + ex.Message);
        }
    }

    private async void BtnInstallApk_Click(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "选择 APK",
            AllowMultiple = true,
            FileTypeFilter = new[] { new FilePickerFileType("Android 安装包") { Patterns = new[] { "*.apk" } } }
        });

        foreach (var file in files)
        {
            var path = file.TryGetLocalPath();
            if (!string.IsNullOrWhiteSpace(path)) await InstallApkAsync(path);
        }
    }

    private async Task InstallApkAsync(string apkPath)
    {
        if (string.IsNullOrEmpty(_serial)) { Toast("请先连接设备", true); return; }

        Busy("正在安装 " + Path.GetFileName(apkPath) + "…", true);
        try
        {
            var r = await Adb.InstallApkAsync(_serial, apkPath, allowDowngrade: true);
            Toast(r.Success ? "安装完成：" + Path.GetFileName(apkPath) : "安装失败：" + r.Message, !r.Success, r.Success);
            if (r.Success && _helper is { IsConnected: true }) await RequestAppsAsync();
        }
        finally { Busy("", false); }
    }
}
