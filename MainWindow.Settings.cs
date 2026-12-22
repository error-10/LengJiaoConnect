using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using LengJiaoConnect.Services;
using Microsoft.Win32;

namespace LengJiaoConnect;

public partial class MainWindow
{
    private DateTime _lastUpdateCheckUtc = DateTime.MinValue;
    private string? _availableRemoteVersion;
    private string? _availableRemoteDownloadUrl;
    private string _lastUpdateServerStamp = "";
    private System.Threading.CancellationTokenSource? _updateDownloadCts;

    private const string RunKeyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "LengJiaoConnect";
    private const string RepoUrl = "https://github.com/error-10/LengJiaoConnect";
    private const string WebsiteUrl = "https://miqwq.com/index.php/%e6%a3%b1%e8%a7%92%e4%ba%92%e8%81%94-%e4%b8%80%e7%ab%99%e5%bc%8f%e7%ac%ac%e4%b8%89%e6%96%b9%e6%89%8b%e6%9c%ba%e7%94%b5%e8%84%91%e4%ba%92%e8%81%94%e8%bd%af%e4%bb%b6/";
    private const string VersionUrl = "https://biu.miqwq.com/index.html";
    private const string ExpectedPoem = "北冥有鱼，其名为鲲，鲲之大，一锅炖不下";

    // 直接读取 .csproj 的 <Version>
    private static readonly string CurrentVersion = ResolveCurrentVersion();

    private static string ResolveCurrentVersion()
    {
        var v = Assembly.GetExecutingAssembly().GetName().Version;
        return v == null ? "3.4.0" : $"{v.Major}.{v.Minor}.{v.Build}";
    }

    private void WireHelperEvents(HelperClient helper, int epoch)
    {
        helper.ClipboardReceived += OnClipboardReceived;
        helper.NotificationReceived += OnNotificationReceived;
        helper.PermissionChanged += OnPermissionChanged;
        helper.MediaChanged += OnMediaChanged;
        helper.AppReceived += OnAppReceived;
        helper.AppsCompleted += OnAppsCompleted;
        helper.SmsReceived += OnSmsReceived;
        helper.Disconnected += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (_deviceEpoch != epoch || !ReferenceEquals(_helper, helper)) return;
            TxtHelperStatus.Text = "助手连接已断开";
            TxtSideHint.Text = "助手未连接";
            UpdateHomeHelper();
            _ = TryReconnectHelperAsync(helper, epoch);
        });
    }

    private async Task TryReconnectHelperAsync(HelperClient helper, int epoch)
    {
        await Task.Delay(2000);
        for (var i = 0; i < 3; i++)
        {
            if (_deviceEpoch != epoch || !ReferenceEquals(_helper, helper) || !_helperInstalled || string.IsNullOrEmpty(_serial))
                return;
            if (helper.IsConnected) return;

            try
            {
                if (await helper.ConnectAsync())
                {
                    if (_deviceEpoch != epoch || !ReferenceEquals(_helper, helper)) return;
                    await helper.CheckPermissionAsync();
                    Dispatcher.UIThread.Post(UpdateHomeHelper);
                    return;
                }
            }
            catch (Exception ex)
            {
                Log.Warn("助手重连失败：" + ex.Message);
            }

            await Task.Delay(3000 * (i + 1));
        }
    }

    private void LoadSettingsUi()
    {
        ChkAutoReconnect.IsChecked = _settings.AutoReconnect;
        ChkSyncClipboard.IsChecked = _settings.SyncClipboard;
        ChkSyncNotifications.IsChecked = _settings.SyncNotifications;
        ChkAutoCopyCode.IsChecked = _settings.AutoCopyNotificationCode;
        ChkSyncApps.IsChecked = _settings.SyncApps;
        ChkSyncSms.IsChecked = _settings.SyncSms;
        ChkShowHidden.IsChecked = _settings.ShowHiddenFiles;
        ChkUseRoot.IsChecked = _settings.UseRoot;

        ChkCastAudio.IsChecked = _settings.CastAudio;
        ChkCastControl.IsChecked = _settings.CastControl;
        ChkCastUhid.IsChecked = _settings.CastUhidKeyboard;
        ChkCastScreenOff.IsChecked = _settings.CastScreenOff;
        (Q0.IsChecked, Q1.IsChecked, Q2.IsChecked) = (_settings.Quality == 0, _settings.Quality == 1, _settings.Quality == 2);

        CmbThemeMode.SelectedIndex = _settings.ThemeMode switch
        {
            "Light" => 1,
            "Dark" => 2,
            _ => 0
        };
        NumLightStart.Value = Math.Clamp(_settings.LightStartHour, 0, 23);
        NumLightEnd.Value = Math.Clamp(_settings.LightEndHour, 1, 24);
        CmbBgStyle.SelectedIndex = _settings.BackgroundStyle switch
        {
            "Gradient" => 1,
            "Bubble" => 2,
            "Flat" => 3,
            _ => 0
        };
        CmbNotifChannel.SelectedIndex = _settings.UseWindowsNativeNotifications ? 0 : 1;

        ApplyThemeAndBgUi();
        UpdateLastEndpointUi();
        TxtVersion.Text = "v" + CurrentVersion;
        TxtSideVersion.Text = "v" + CurrentVersion;
        TxtRemoteVersion.Text = "等待检查";
        TxtUpdateBadge.Text = "待检查";
        SyncAutoStartCheckbox();
    }

    private void ApplyThemeAndBgUi()
    {
        App.ApplyThemeFromSettings();
        var active = SukiUI.SukiTheme.GetInstance().ActiveBaseTheme;
        var isLight = active == Avalonia.Styling.ThemeVariant.Light;
        TxtThemeIcon.Text = isLight ? "\uE706" : "\uE708";
        try
        {
            var logoUri = new Uri(isLight
                ? "avares://LengJiaoConnect/Assets/app-logo.png"
                : "avares://LengJiaoConnect/Assets/app-logo-white.png");
            var logoBmp = new Avalonia.Media.Imaging.Bitmap(Avalonia.Platform.AssetLoader.Open(logoUri));
            ImgTitleLogo.Source = logoBmp;
            ImgAboutLogo.Source = logoBmp;
        }
        catch { }

        var modeText = _settings.ThemeMode switch
        {
            "Light" => "始终浅色",
            "Dark" => "始终深色",
            _ => $"按时间自动（{_settings.LightStartHour:00}:00–{_settings.LightEndHour:00}:00 浅色，当前{(isLight ? "浅色" : "深色")}）"
        };
        TxtThemeSummary.Text = modeText;
        ToolTip.SetTip(BtnThemeQuick, $"当前主题：{modeText}（点击切换）");
        PanelAutoHours.IsVisible = string.Equals(_settings.ThemeMode, "Auto", StringComparison.OrdinalIgnoreCase);

        BackgroundStyle = _settings.BackgroundStyle switch
        {
            "Gradient" => SukiUI.Enums.SukiBackgroundStyle.Gradient,
            "Bubble" => SukiUI.Enums.SukiBackgroundStyle.Bubble,
            "Flat" => SukiUI.Enums.SukiBackgroundStyle.Flat,
            _ => SukiUI.Enums.SukiBackgroundStyle.GradientSoft
        };
        BackgroundAnimationEnabled = !string.Equals(_settings.BackgroundStyle, "Flat", StringComparison.OrdinalIgnoreCase);
    }

    private void BtnThemeQuick_Click(object? sender, RoutedEventArgs e)
    {
        _settings.ThemeMode = _settings.ThemeMode switch
        {
            "Auto" => "Light",
            "Light" => "Dark",
            _ => "Auto"
        };
        SettingsStore.Save();
        _uiReady = false;
        CmbThemeMode.SelectedIndex = _settings.ThemeMode switch
        {
            "Light" => 1,
            "Dark" => 2,
            _ => 0
        };
        _uiReady = true;
        ApplyThemeAndBgUi();
        Toast("主题已切换：" + (_settings.ThemeMode == "Auto" ? "按时间自动" : _settings.ThemeMode == "Light" ? "浅色" : "深色"));
    }

    private void ThemeSetting_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (!_uiReady) return;
        if (CmbThemeMode.SelectedItem is ComboBoxItem { Tag: string mode })
        {
            _settings.ThemeMode = mode;
            SettingsStore.Save();
            ApplyThemeAndBgUi();
        }
    }

    private void LightHours_Changed(object? sender, NumericUpDownValueChangedEventArgs e)
    {
        if (!_uiReady) return;
        _settings.LightStartHour = (int)Math.Clamp(NumLightStart.Value ?? 6, 0, 23);
        _settings.LightEndHour = (int)Math.Clamp(NumLightEnd.Value ?? 18, 1, 24);
        SettingsStore.Save();
        ApplyThemeAndBgUi();
    }

    private void BgStyle_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (!_uiReady) return;
        if (CmbBgStyle.SelectedItem is ComboBoxItem { Tag: string style })
        {
            _settings.BackgroundStyle = style;
            SettingsStore.Save();
            ApplyThemeAndBgUi();
        }
    }

    private void NotifChannel_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (!_uiReady) return;
        if (CmbNotifChannel.SelectedItem is ComboBoxItem { Tag: string tag })
        {
            _settings.UseWindowsNativeNotifications = tag != "overlay";
            SettingsStore.Save();
        }
    }

    private void Setting_Changed(object? sender, RoutedEventArgs e)
    {
        if (!_uiReady) return;

        _settings.AutoReconnect = ChkAutoReconnect.IsChecked == true;
        _settings.SyncClipboard = ChkSyncClipboard.IsChecked == true;
        _settings.SyncNotifications = ChkSyncNotifications.IsChecked == true;
        _settings.AutoCopyNotificationCode = ChkAutoCopyCode.IsChecked == true;
        _settings.SyncApps = ChkSyncApps.IsChecked == true;
        _settings.SyncSms = ChkSyncSms.IsChecked == true;
        SettingsStore.Save();

        if (ReferenceEquals(sender, ChkAutoStart))
        {
            var enabled = ChkAutoStart.IsChecked == true;
            _settings.AutoStart = enabled;
            SetAutoStart(enabled);
            SettingsStore.Save();
        }

        if (ReferenceEquals(sender, ChkSyncApps) && _settings.SyncApps) _ = RequestAppsAsync();
        if (ReferenceEquals(sender, ChkSyncSms) && _settings.SyncSms) _ = RequestSmsAsync();
    }

    private void SyncAutoStartCheckbox()
    {
        var stored = ReadAutoStartValue();
        var enabled = SamePath(stored, Environment.ProcessPath);

        if (!enabled && !string.IsNullOrWhiteSpace(stored) && SetAutoStart(true)) enabled = true;

        _settings.AutoStart = enabled;
        ChkAutoStart.IsChecked = enabled;
    }

    private static string? ReadAutoStartValue()
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath);
            return key?.GetValue(RunValueName) as string;
        }
        catch (Exception ex)
        {
            Log.Warn("读自启注册表失败：" + ex.Message);
            return null;
        }
    }

    private static bool SamePath(string? stored, string? exe)
    {
        if (string.IsNullOrWhiteSpace(stored) || string.IsNullOrWhiteSpace(exe)) return false;
        return string.Equals(stored.Trim().Trim('"'), exe.Trim().Trim('"'), StringComparison.OrdinalIgnoreCase);
    }

    private static bool SetAutoStart(bool enabled)
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            if (key == null) return false;

            if (enabled)
            {
                var exe = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exe)) return false;
                key.SetValue(RunValueName, "\"" + exe + "\"");
            }
            else
            {
                key.DeleteValue(RunValueName, throwOnMissingValue: false);
            }

            return true;
        }
        catch (Exception ex)
        {
            Log.Warn("写自启注册表失败：" + ex.Message);
            return false;
        }
    }

    private async Task RefreshHelperStatusAsync()
    {
        if (string.IsNullOrEmpty(_serial))
        {
            TxtHelperStatus.Text = "助手：未连接设备";
            TxtPhoneUpdate.Text = "未连接设备";
            BtnPhoneUpdate.IsVisible = false;
            _helperInstalled = false;
            UpdateHomeHelper();
            return;
        }

        try
        {
            var installed = await Adb.IsInstalledAsync(_serial, "com.lengjiao.helper");
            if (!installed)
            {
                TxtHelperStatus.Text = "助手未安装，可点击下方按钮安装";
                UpdatePhoneUpdateHint("");
                _helperInstalled = false;
                UpdateHomeHelper();
                return;
            }

            var version = await Adb.ShellTextAsync(_serial, "dumpsys package com.lengjiao.helper | grep versionName");
            var granted = await ProbeNotificationPermissionAsync();
            var installedVer = version.Contains("versionName=") ? version.Split('=').Last().Trim() : "";
            TxtHelperStatus.Text = $"助手已安装{(installedVer.Length > 0 ? " · v" + installedVer : "")} · 通知监听{(granted ? "已授权" : "未授权")}";
            _helperInstalled = true;
            _helperNotif = granted;
            UpdatePhoneUpdateHint(installedVer);
            UpdateHomeHelper();
        }
        catch (Exception ex)
        {
            TxtHelperStatus.Text = "读取助手状态失败：" + ex.Message;
        }
    }

    private static string ReadApkVersionName()
    {
        try
        {
            var manifest = Path.Combine(AppContext.BaseDirectory, "HelperApk", "AndroidManifest.xml");
            if (!File.Exists(manifest)) return "";
            var m = Regex.Match(File.ReadAllText(manifest), "android:versionName=\"([^\"]+)\"");
            return m.Success ? m.Groups[1].Value : "";
        }
        catch { return ""; }
    }

    /// <summary>手机助手版本比对：已安装版本低于内置包时显示「更新助手」。</summary>
    private void UpdatePhoneUpdateHint(string installedVer)
    {
        var apkVer = ReadApkVersionName();
        if (string.IsNullOrEmpty(apkVer))
        {
            TxtPhoneUpdate.Text = "—";
            BtnPhoneUpdate.IsVisible = false;
            return;
        }
        if (string.IsNullOrEmpty(installedVer))
        {
            TxtPhoneUpdate.Text = $"未安装 · 可安装 v{apkVer}";
            BtnPhoneUpdate.Content = "安装助手";
            BtnPhoneUpdate.IsVisible = true;
            return;
        }
        var newer = Version.TryParse(installedVer, out var a) && Version.TryParse(apkVer, out var b) && b > a;
        TxtPhoneUpdate.Text = newer ? $"v{installedVer} → 可更新至 v{apkVer}" : $"v{installedVer} · 已是最新";
        BtnPhoneUpdate.Content = "更新助手";
        BtnPhoneUpdate.IsVisible = newer;
    }

    private string HelperApkPath => Path.Combine(AppContext.BaseDirectory, "HelperApk", "LengJiaoHelper.apk");

    private readonly HashSet<string> _helperOffered = new(StringComparer.OrdinalIgnoreCase);
    private bool _helperInstalled;
    private bool _helperSms;
    private bool _helperNotif;

    private async void BtnInstallHelper_Click(object? sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_serial)) { Toast("请先连接设备", true); return; }
        await InstallHelperAsync(interactive: true);
    }

    private async Task MaybeOfferHelperAsync(bool force = false)
    {
        if (string.IsNullOrEmpty(_serial)) return;
        if (!force && !_helperOffered.Add(_serial)) return;

        try
        {
            if (await Adb.IsInstalledAsync(_serial, "com.lengjiao.helper"))
            {
                _helperInstalled = true;
                UpdateHomeHelper();
                await EnsureHelperPermissionsAsync(interactive: force);
                return;
            }

            var install = await ConfirmAsync(
                "安装手机助手",
                "剪贴板同步、通知转发、短信读取与应用列表同步依赖手机端辅助应用（约 165 KB，仅需安装一次）。\n\n" +
                "国产手机建议先在「开发者选项」中开启对应开关以支持自动安装与自动授权：\n" +
                "• 小米/红米：开启「USB 安装」与「USB 调试（安全设置）」\n" +
                "• OPPO/一加/真我：开启「禁止权限监控」\n" +
                "• vivo/iQOO：开启「USB 安装」  ·  华为/荣耀：关闭「监控 ADB 安装应用」",
                "安装",
                "暂不安装");

            if (install) await InstallHelperAsync(interactive: true);
        }
        catch (Exception ex)
        {
            Log.Warn("提示安装助手失败：" + ex.Message);
        }
    }

    private async Task<bool> InstallHelperAsync(bool interactive)
    {
        if (string.IsNullOrEmpty(_serial)) { if (interactive) Toast("请先连接设备", true); return false; }
        if (!File.Exists(HelperApkPath)) { if (interactive) Toast("找不到助手 APK：" + HelperApkPath, true); return false; }

        var serial = _serial;
        BtnInstallHelper.IsEnabled = false;
        using var installCts = new System.Threading.CancellationTokenSource();
        if (interactive)
        {
            Busy("正在安装助手…", true,
                "若手机弹出安装确认框，请在手机端点击「安装」",
                () => installCts.Cancel());
        }

        var installedOk = false;
        var canceled = false;
        try
        {
            var r = await Adb.InstallApkAsync(serial, HelperApkPath, allowDowngrade: true, grantPermissions: true, ct: installCts.Token);
            if (installCts.IsCancellationRequested)
            {
                canceled = true;
                // 用户点取消时再复查一次，若手机侧其实已经装上则继续后续建连与权限引导
                if (!await Adb.IsInstalledAsync(serial, "com.lengjiao.helper"))
                {
                    if (interactive) Toast("已取消安装助手");
                    return false;
                }
            }
            else if (!r.Success)
            {
                // 部分国产 ROM 自定义安装器会在手机端装完但返回非标准退出码，复查一次包状态
                if (!await Adb.IsInstalledAsync(serial, "com.lengjiao.helper"))
                {
                    if (interactive) Toast("安装失败：" + r.Message, true);
                    Log.Warn("助手安装失败：" + r.Message);
                    return false;
                }
                Log.Warn("adb install 返回异常但检测到助手已安装：" + r.Message);
            }

            installedOk = true;
            if (interactive)
                Busy("正在配置权限并连接助手…", true, "正在尝试自动解锁受限设置并授予权限");

            await TryAutoGrantHelperPermissionsAsync(serial);
            await RefreshHelperStatusAsync();
            await ConnectHelperAfterInstallAsync(serial, interactive);
        }
        finally
        {
            // 务必在弹出任何权限引导对话框之前关闭 BusyOverlay，杜绝遮罩压死弹窗
            if (interactive) Busy("", false);
            BtnInstallHelper.IsEnabled = true;
        }

        if (installedOk && !canceled)
            await EnsureHelperPermissionsAsync(interactive);
        return installedOk;
    }

    private async Task TryAutoGrantHelperPermissionsAsync(string serial)
    {
        // 1. 解锁 Android 13+ 侧载受限设置（解决「通知使用权」开关呈灰色无法打开的问题）
        var r1 = await Adb.ShellAsync(serial, "appops set com.lengjiao.helper ACCESS_RESTRICTED_SETTINGS allow", 8000);
        if (!r1.Ok) Log.Warn("解锁受限设置未生效：" + r1.Best);

        // 2. 授予通知使用权：优先用 cmd notification allow_listener，失败则尝试写入 enabled_notification_listeners
        const string component = "com.lengjiao.helper/com.lengjiao.helper.HelperService";
        var r2 = await Adb.ShellAsync(serial, $"cmd notification allow_listener {component}", 8000);
        var notifGranted = await ProbeNotificationPermissionAsync();
        if (!notifGranted)
        {
            if (!r2.Ok) Log.Warn("cmd notification allow_listener 未生效：" + r2.Best);
            var existing = (await Adb.ShellTextAsync(serial, "settings get secure enabled_notification_listeners", 6000)).Trim();
            var next = string.IsNullOrEmpty(existing) || existing == "null"
                ? component
                : (existing.Contains(component, StringComparison.Ordinal) ? existing : existing + ":" + component);
            var r2b = await Adb.ShellAsync(serial, $"settings put secure enabled_notification_listeners {Adb.Quote(next)}", 8000);
            if (!r2b.Ok) Log.Warn("写入 enabled_notification_listeners 未生效：" + r2b.Best);
        }

        // 3. 授予读取短信权限
        var r3 = await Adb.ShellAsync(serial, "pm grant com.lengjiao.helper android.permission.READ_SMS", 8000);
        if (!r3.Ok) Log.Warn("pm grant READ_SMS 未生效：" + r3.Best);

        // 4. 放行后台白名单并主动唤醒透明 WakeActivity，解除新装包 STOPPED 冻结态
        await HelperClient.WakeHelperOnPhoneAsync(serial);
    }

    private async Task<bool> ConnectHelperAfterInstallAsync(string serial, bool interactive)
    {
        if (!string.Equals(_serial, serial, StringComparison.Ordinal)) return false;

        if (_helper != null)
        {
            _helper.Dispose();
            _helper = null;
        }
        var helper = new HelperClient(serial);
        var epoch = _deviceEpoch;
        _helper = helper;
        WireHelperEvents(helper, epoch);

        if (await helper.ConnectAsync())
        {
            await helper.CheckPermissionAsync();
            if (_settings.SyncApps) await RequestAppsAsync();
            if (_settings.SyncSms) await RequestSmsAsync();
            await helper.RequestMediaAsync();
            if (interactive) Toast("助手已就绪并建立连接", success: true);
            return true;
        }

        if (interactive)
            Toast("助手已安装，请按提示完成权限授权后自动连接", true);
        return false;
    }

    private async Task EnsureHelperPermissionsAsync(bool interactive)
    {
        if (string.IsNullOrEmpty(_serial)) return;

        try
        {
            var serial = _serial;
            var epoch = _deviceEpoch;
            var notifOk = await ProbeNotificationPermissionAsync();
            var smsOk = await ProbeSmsPermissionAsync();

            if (!notifOk || !smsOk)
            {
                await TryAutoGrantHelperPermissionsAsync(serial);
                notifOk = await ProbeNotificationPermissionAsync();
                smsOk = await ProbeSmsPermissionAsync();
            }

            _helperSms = smsOk;
            _helperNotif = notifOk;
            UpdateHomeHelper();

            if (!interactive || (smsOk && notifOk)) return;

            if (!notifOk)
            {
                var open = await ConfirmAsync(
                    "需要开启「通知使用权」",
                    "自动授权被手机系统拦截。建议在手机「开发者选项」开启安全调试开关（小米：USB 调试（安全设置）；OPPO/一加：禁止权限监控），开启后重新点击「安装 / 更新助手」即可自动完成。\n\n" +
                    "也可现在手动授权：在系统「通知使用权 / 设备与应用通知」中勾选「棱角互联助手」（注意：不是应用信息里的「允许通知」，该开关置灰属正常；若通知使用权里开关呈灰色，请先在应用详情右上角「⋮ → 允许受限设置」解锁）。",
                    "打开通知使用权",
                    "稍后手动设置");

                if (open)
                {
                    var r = await Adb.ShellAsync(serial, "am start -a android.settings.ACTION_NOTIFICATION_LISTENER_SETTINGS", 8000);
                    if (!r.Ok)
                        await Adb.ShellAsync(serial, "am start -a android.settings.SETTINGS", 8000);
                    Toast("已在手机打开设置页，开启「通知使用权」后将自动连接");
                    _ = PollPermissionsAndReconnectAsync(serial, epoch, watchNotif: true, watchSms: false);
                }
            }

            if (!smsOk)
            {
                var open = await ConfirmAsync(
                    "需要开启「读取短信」权限",
                    "如需同步短信与验证码，请为「棱角互联助手」授予「短信」权限（若刚才「通知使用权」为灰色，也可在此页面右上角「⋮ → 允许受限设置」一并解锁）。\n\n" +
                    "是否立即在手机端打开助手的应用详情页？",
                    "打开应用详情",
                    "稍后手动设置");

                if (open)
                {
                    await Adb.ShellAsync(serial, "am start -a android.settings.APPLICATION_DETAILS_SETTINGS -d package:com.lengjiao.helper", 8000);
                    Toast("已在手机打开应用详情页，授权后将自动生效");
                    _ = PollPermissionsAndReconnectAsync(serial, epoch, watchNotif: !notifOk, watchSms: true);
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warn("检查助手权限失败：" + ex.Message);
        }
    }

    /// <summary>后台非阻塞轮询权限状态（最长 90 秒），检测到用户授权后自动刷新并重连助手。</summary>
    private async Task PollPermissionsAndReconnectAsync(string serial, int epoch, bool watchNotif, bool watchSms)
    {
        var deadline = DateTime.UtcNow.AddSeconds(90);
        var notifDone = !watchNotif;
        var smsDone = !watchSms;

        while (DateTime.UtcNow < deadline && (!notifDone || !smsDone))
        {
            await Task.Delay(2000);
            if (_deviceEpoch != epoch || !string.Equals(_serial, serial, StringComparison.Ordinal)) return;

            try
            {
                if (!notifDone && await ProbeNotificationPermissionAsync())
                {
                    notifDone = true;
                    _helperNotif = true;
                    await RefreshHelperStatusAsync();
                    if (_helper is not { IsConnected: true })
                        await ConnectHelperAfterInstallAsync(serial, interactive: false);
                    Dispatcher.UIThread.Post(() =>
                    {
                        UpdateHomeHelper();
                        Toast("通知使用权已授权，助手已自动连接", success: true);
                    });
                }

                if (!smsDone && await ProbeSmsPermissionAsync())
                {
                    smsDone = true;
                    _helperSms = true;
                    if (_helper is { IsConnected: true } && _settings.SyncSms)
                        await RequestSmsAsync();
                    Dispatcher.UIThread.Post(() =>
                    {
                        UpdateHomeHelper();
                        Toast("短信权限已授权", success: true);
                    });
                }
            }
            catch { }
        }
    }

    private async Task<bool> ProbeNotificationPermissionAsync()
    {
        if (string.IsNullOrEmpty(_serial)) return false;
        var listeners = await Adb.ShellTextAsync(_serial, "settings get secure enabled_notification_listeners");
        if (listeners.Contains("com.lengjiao.helper", StringComparison.Ordinal)) return true;

        // Android 14+ / ColorOS 等新版系统已将通知监听白名单迁至 NotificationManagerService 内部，兜底查 dumpsys
        var dump = await Adb.ShellTextAsync(_serial,
            "dumpsys notification | grep -E 'com\\.lengjiao\\.helper/(com\\.lengjiao\\.helper\\.)?HelperService'", 6000);
        return dump.Contains("com.lengjiao.helper", StringComparison.Ordinal);
    }

    private async Task<bool> ProbeSmsPermissionAsync()
    {
        if (string.IsNullOrEmpty(_serial)) return false;

        var dumpsys = await Adb.ShellTextAsync(_serial, "dumpsys package com.lengjiao.helper | grep READ_SMS");
        if (dumpsys.Contains("granted=true")) return true;

        await Adb.ShellAsync(_serial, "pm grant com.lengjiao.helper android.permission.READ_SMS");
        dumpsys = await Adb.ShellTextAsync(_serial, "dumpsys package com.lengjiao.helper | grep READ_SMS");
        return dumpsys.Contains("granted=true");
    }

    private void UpdateHomeHelper()
    {
        if (TxtHelperHome is null || DotHelper is null) return;

        string text;
        IBrush brush;

        if (string.IsNullOrEmpty(_serial))
        {
            text = "高级互联 · 未连接设备";
            brush = BrushOffline;
        }
        else if (!_helperInstalled)
        {
            text = "高级互联 · 未安装，点击安装";
            brush = BrushWarn;
        }
        else if (_helper?.IsConnected != true)
        {
            text = "高级互联 · 未连接，点击重试";
            brush = BrushWarn;
        }
        else if (!_helperSms || !_helperNotif)
        {
            var missing = !_helperSms && !_helperNotif ? "短信、通知权限" : (!_helperSms ? "短信权限" : "通知权限");
            text = $"高级互联 · 已连接 · 缺少{missing}，点击授权";
            brush = BrushWarn;
        }
        else
        {
            text = "高级互联 · 已连接";
            brush = BrushOnline;
        }

        TxtHelperHome.Text = text;
        DotHelper.Fill = brush;
    }

    private async void BtnHomeHelper_Click(object? sender, PointerPressedEventArgs e)
    {
        if (string.IsNullOrEmpty(_serial))
        {
            Toast("请先连接设备", true);
            return;
        }

        if (!_helperInstalled)
        {
            await MaybeOfferHelperAsync(force: true);
            return;
        }

        if (_helper?.IsConnected != true)
        {
            Busy("正在重连助手…", true);
            var ok = false;
            try
            {
                if (_helper == null)
                {
                    _helper = new HelperClient(_serial);
                    WireHelperEvents(_helper, _deviceEpoch);
                }
                ok = await _helper.ConnectAsync();
                if (ok)
                {
                    await _helper.CheckPermissionAsync();
                    if (_settings.SyncApps) await RequestAppsAsync();
                    if (_settings.SyncSms) await RequestSmsAsync();
                    await _helper.RequestMediaAsync();
                }
            }
            catch (Exception ex) { Log.Warn("助手重连失败：" + ex.Message); }
            Busy("", false);
            await RefreshHelperStatusAsync();
            if (ok)
            {
                Toast("助手已重新连接", success: true);
            }
            else
            {
                var notifGranted = await ProbeNotificationPermissionAsync();
                Toast(notifGranted
                    ? "通知权限已开但手机冻结了助手后台，请在「耗电管理」开启允许自启动/后台运行，或在设置页更新助手"
                    : "助手连接失败，请确认手机端「通知使用权 / 设备与应用通知」处于开启状态", true);
            }
            return;
        }

        if (!_helperSms || !_helperNotif)
        {
            await EnsureHelperPermissionsAsync(interactive: true);
            return;
        }

        Toast("高级互联运行正常，剪贴板、通知与短信已开启同步", success: true);
    }

    private async void BtnRevokeHelper_Click(object? sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_serial)) { Toast("请先连接设备", true); return; }
        if (!await ConfirmAsync("停用助手", "将从手机卸载「棱角互联助手」，剪贴板、通知、短信与应用列表同步将随之停止。", "卸载", "取消")) return;

        Busy("正在卸载…", true);
        try
        {
            if (_helper != null) { _helper.Dispose(); _helper = null; }
            var r = await Adb.RunAsync(new[] { "-s", _serial, "uninstall", "com.lengjiao.helper" });
            var ok = r.Best.Contains("Success");
            Toast(ok ? "助手已卸载" : "卸载失败：" + r.Best, !ok, ok);
            await RefreshHelperStatusAsync();
        }
        finally { Busy("", false); }
    }

    // ───────────────────────── 软件内更新检查与弹窗 ─────────────────────────

    private sealed record UpdatePage(string Html, DateTimeOffset ServerTime, string CacheState);

    private async Task<UpdatePage?> FetchUpdatePageAsync()
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        http.DefaultRequestHeaders.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue
        {
            NoCache = true,
            NoStore = true,
            MaxAge = TimeSpan.Zero
        };
        http.DefaultRequestHeaders.Pragma.ParseAdd("no-cache");

        for (var attempt = 0; attempt < 2; attempt++)
        {
            var url = VersionUrl + "?t=" + DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + "-" + attempt;
            using var resp = await http.GetAsync(url);
            resp.EnsureSuccessStatusCode();

            var html = await resp.Content.ReadAsStringAsync();
            var serverTime = resp.Headers.Date ?? DateTimeOffset.UtcNow;
            var xcache = resp.Headers.TryGetValues("X-Cache", out var cacheValues)
                ? string.Join(",", cacheValues)
                : "";
            var age = resp.Headers.Age?.TotalSeconds ?? 0;

            var cached = xcache.Contains("HIT", StringComparison.OrdinalIgnoreCase) || age > 60;
            if (resp.Headers.TryGetValues("X-Swift-CacheTime", out var swiftValues)
                && int.TryParse(swiftValues.FirstOrDefault(), out var swiftSeconds)
                && swiftSeconds > 60)
            {
                cached = true;
            }

            if (!cached) return new UpdatePage(html, serverTime, xcache);

            Log.Warn($"更新检查：疑似 CDN 缓存（X-Cache={xcache}, Age={age:F0}s），重试一次");
        }

        return null;
    }

    private void SetUpdateBadge(string text, string bgHex, string fgHex, bool hasUpdate)
    {
        TxtUpdateBadge.Text = text;
        BadgeUpdateState.Background = new SolidColorBrush(Color.Parse(bgHex));
        TxtUpdateBadge.Foreground = new SolidColorBrush(Color.Parse(fgHex));
        BadgeNavUpdate.IsVisible = hasUpdate;
        BtnOpenUpdateModal.IsVisible = hasUpdate;
    }

    private async Task<string?> CheckUpdatesAsync(bool silent)
    {
        BtnCheckUpdate.IsEnabled = false;
        SetUpdateBadge("检查中…", "#186FD3FF", "#8EE0FF", false);
        try
        {
            var page = await FetchUpdatePageAsync();
            if (page is null)
            {
                TxtUpdateStatus.Text = "返回内容为缓存页面，已跳过本次检查，请稍后重试";
                SetUpdateBadge("缓存跳过", "#24FFD166", "#FFD166", false);
                return null;
            }

            var serverLocal = page.ServerTime.ToOffset(TimeSpan.FromHours(8));
            var skew = (DateTimeOffset.UtcNow - page.ServerTime).Duration();
            Log.Info($"更新检查：服务器时间 {serverLocal:yyyy-MM-dd HH:mm:ss}，本地时间 {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss}，偏差 {skew.TotalSeconds:F0}s，X-Cache={page.CacheState}");
            if (skew > TimeSpan.FromMinutes(30))
            {
                TxtUpdateStatus.Text = $"服务器时间偏差过大（相差 {skew.TotalMinutes:F0} 分钟），可能为缓存页或服务端异常，已跳过本次检查";
                SetUpdateBadge("时间异常", "#24FFD166", "#FFD166", false);
                return null;
            }

            var html = page.Html;

            var poem = Regex.Match(html, @"<div id=""poem"">\s*(?<p>[^<]+)\s*</div>");
            if (!poem.Success || !poem.Groups["p"].Value.Contains(ExpectedPoem))
            {
                TxtUpdateStatus.Text = "校验失败：页面校验语不匹配，返回内容可能异常，已中止更新检查";
                SetUpdateBadge("校验失败", "#2AFF6B6B", "#FFB4AB", false);
                return null;
            }

            var version = Regex.Match(html, @"<div id=""version"">\s*(?<v>[^<]+)\s*</div>");
            if (!version.Success)
            {
                if (!silent) TxtUpdateStatus.Text = "未能解析到版本号";
                SetUpdateBadge("解析失败", "#24FFD166", "#FFD166", false);
                return null;
            }

            var remote = version.Groups["v"].Value.Trim();
            if (!Regex.IsMatch(remote, @"^\d+\.\d+(\.\d+)?$"))
            {
                TxtUpdateStatus.Text = $"版本号格式异常（{remote}），已中止更新检查";
                SetUpdateBadge("格式异常", "#2AFF6B6B", "#FFB4AB", false);
                return null;
            }

            _lastUpdateCheckUtc = DateTime.UtcNow;
            _lastUpdateServerStamp = serverLocal.ToString("yyyy-MM-dd HH:mm");

            if (Version.TryParse(remote, out var rv) && Version.TryParse(CurrentVersion, out var cv) && rv > cv)
            {
                _availableRemoteVersion = remote;
                var dlMatch = Regex.Match(html, @"<div id=""download"">\s*(?<u>https?://[^<\s]+)\s*</div>");
                _availableRemoteDownloadUrl = dlMatch.Success
                    ? dlMatch.Groups["u"].Value.Trim()
                    : $"{RepoUrl}/releases/download/v{remote}/LengJiaoConnect-Setup-{remote}.exe";

                TxtRemoteVersion.Text = "可更新至 v" + remote;
                TxtUpdateStatus.Text = $"检测到新版本 v{remote}（服务器校时 {_lastUpdateServerStamp} · 内容校验通过）";
                SetUpdateBadge($"新版本 v{remote}", "#28FF8A65", "#FFB49A", true);
                return remote;
            }

            _availableRemoteVersion = null;
            _availableRemoteDownloadUrl = null;
            TxtRemoteVersion.Text = "已是最新版本";
            TxtUpdateStatus.Text = $"当前已是最新版本（服务器校时 {_lastUpdateServerStamp} · 内容校验通过）";
            SetUpdateBadge("已是最新", "#1F56D364", "#7EE787", false);
            return null;
        }
        catch (Exception ex)
        {
            if (!silent) TxtUpdateStatus.Text = "检查更新失败：" + ex.Message;
            SetUpdateBadge("检查失败", "#2AFF6B6B", "#FFB4AB", false);
            Log.Warn("检查更新失败：" + ex.Message);
            return null;
        }
        finally
        {
            BtnCheckUpdate.IsEnabled = true;
        }
    }

    private async Task CheckUpdatesOnStartupAsync()
    {
        await Task.Delay(900);
        var remote = await CheckUpdatesAsync(silent: true);
        if (string.IsNullOrEmpty(remote)) return;
        ShowUpdateModal(remote, force: false);
    }

    private async Task CheckUpdatesOnShowAsync()
    {
        if (DateTime.UtcNow - _lastUpdateCheckUtc < TimeSpan.FromMinutes(30)) return;
        var remote = await CheckUpdatesAsync(silent: true);
        if (string.IsNullOrEmpty(remote)) return;
        ShowUpdateModal(remote, force: false);
    }

    private void ShowUpdateModal(string remote, bool force)
    {
        if (!force && string.Equals(_settings.LastUpdatePrompt, remote, StringComparison.OrdinalIgnoreCase)) return;
        if (DialogOverlay.IsVisible || InfoOverlay.IsVisible) return;

        TxtUpdateModalCurrent.Text = "v" + CurrentVersion;
        TxtUpdateModalTarget.Text = "v" + remote;
        TxtUpdateModalMeta.Text = string.IsNullOrEmpty(_lastUpdateServerStamp)
            ? "内容与服务器时间校验通过"
            : $"内容校验通过 · 服务器校时 {_lastUpdateServerStamp}";
        TxtUpdateModalBody.Text = $"新版本 v{remote} 已发布。点击「立即一键更新」即可自动下载安装包并静默完成升级与重启，你的配置、缓存与常用应用记录将完整保留。";
        PanelUpdateProgress.IsVisible = false;
        BarUpdateDownload.IsIndeterminate = false;
        BarUpdateDownload.Value = 0;
        TxtUpdateProgress.Text = "";
        BtnUpdateGo.Content = "立即一键更新";
        BtnUpdateGo.IsEnabled = true;
        BtnUpdateSkip.IsEnabled = true;
        BtnUpdateLater.IsEnabled = true;
        UpdateOverlay.IsVisible = true;
        AnimateIn(UpdateOverlay, 8, 200);
    }

    private void BtnOpenUpdateModal_Click(object? sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(_availableRemoteVersion))
            ShowUpdateModal(_availableRemoteVersion, force: true);
    }

    private void BtnUpdateWebsite_Click(object? sender, RoutedEventArgs e) => OpenUrl(WebsiteUrl);

    private async void BtnUpdateGo_Click(object? sender, RoutedEventArgs e)
    {
        // 下载进行中再次点击即为取消
        if (_updateDownloadCts is not null)
        {
            _updateDownloadCts.Cancel();
            return;
        }

        var remote = _availableRemoteVersion;
        if (string.IsNullOrEmpty(remote))
        {
            OpenUrl(WebsiteUrl);
            return;
        }

        var downloadUrl = string.IsNullOrWhiteSpace(_availableRemoteDownloadUrl)
            ? $"{RepoUrl}/releases/download/v{remote}/LengJiaoConnect-Setup-{remote}.exe"
            : _availableRemoteDownloadUrl;

        await DownloadAndApplyUpdateAsync(remote, downloadUrl);
    }

    private async Task DownloadAndApplyUpdateAsync(string remote, string downloadUrl)
    {
        var cts = new System.Threading.CancellationTokenSource();
        _updateDownloadCts = cts;

        PanelUpdateProgress.IsVisible = true;
        BarUpdateDownload.IsIndeterminate = true;
        BarUpdateDownload.Value = 0;
        TxtUpdateProgress.Text = "正在连接更新服务器…";
        BtnUpdateGo.Content = "取消下载";
        BtnUpdateSkip.IsEnabled = false;
        BtnUpdateLater.IsEnabled = false;

        var tempDir = Path.Combine(Path.GetTempPath(), "LengJiaoConnect", "updates");
        var targetExe = Path.Combine(tempDir, $"LengJiaoConnect-Setup-{remote}.exe");
        var partFile = targetExe + ".part";

        try
        {
            Directory.CreateDirectory(tempDir);
            if (File.Exists(partFile)) File.Delete(partFile);

            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("LengJiaoConnect/" + CurrentVersion);

            using var resp = await http.GetAsync(downloadUrl, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            resp.EnsureSuccessStatusCode();

            var totalBytes = resp.Content.Headers.ContentLength ?? -1L;
            if (totalBytes > 0) BarUpdateDownload.IsIndeterminate = false;

            await using (var netStream = await resp.Content.ReadAsStreamAsync(cts.Token))
            await using (var fs = new FileStream(partFile, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[81920];
                long received = 0;
                var sw = Stopwatch.StartNew();
                var lastReportMs = 0L;

                while (true)
                {
                    var read = await netStream.ReadAsync(buffer, cts.Token);
                    if (read <= 0) break;
                    await fs.WriteAsync(buffer.AsMemory(0, read), cts.Token);
                    received += read;

                    var nowMs = sw.ElapsedMilliseconds;
                    if (nowMs - lastReportMs >= 120 || (totalBytes > 0 && received >= totalBytes))
                    {
                        lastReportMs = nowMs;
                        var secs = Math.Max(0.1, nowMs / 1000.0);
                        var speedMb = received / 1024.0 / 1024.0 / secs;
                        if (totalBytes > 0)
                        {
                            var pct = Math.Clamp(received * 100.0 / totalBytes, 0, 100);
                            BarUpdateDownload.Value = pct;
                            TxtUpdateProgress.Text = $"正在下载 v{remote}… {pct:0}%（{received / 1024.0 / 1024.0:0.0} / {totalBytes / 1024.0 / 1024.0:0.0} MB · {speedMb:0.0} MB/s）";
                        }
                        else
                        {
                            TxtUpdateProgress.Text = $"正在下载 v{remote}… {received / 1024.0 / 1024.0:0.0} MB（{speedMb:0.0} MB/s）";
                        }
                    }
                }
            }

            // 校验下载产物：非空且为合法 Windows PE 可执行文件（MZ 头）
            var fi = new FileInfo(partFile);
            if (!fi.Exists || fi.Length < 1024 * 1024)
                throw new InvalidDataException("安装包文件体积异常，可能未下载完整");

            var magic = new byte[2];
            using (var checkFs = File.OpenRead(partFile))
                if (checkFs.Read(magic, 0, 2) < 2 || magic[0] != (byte)'M' || magic[1] != (byte)'Z')
                    throw new InvalidDataException("下载内容不是有效的 Windows 安装程序");

            if (File.Exists(targetExe)) File.Delete(targetExe);
            File.Move(partFile, targetExe);

            BarUpdateDownload.IsIndeterminate = true;
            TxtUpdateProgress.Text = "下载完成，正在静默安装并自动重启…";
            Log.Info("Update", $"安装包已就绪，启动静默升级：{targetExe}");

            var installArgs = BuildSilentInstallerArgs();
            Process.Start(new ProcessStartInfo
            {
                FileName = targetExe,
                Arguments = installArgs,
                UseShellExecute = true
            });

            // 立即释放单实例互斥锁再安全退出，确保静默安装程序覆写并自动拉起新版时零竞争
            App.ReleaseSingleInstanceMutex();
            await Task.Delay(250);
            RealExit();
        }
        catch (OperationCanceledException)
        {
            try { if (File.Exists(partFile)) File.Delete(partFile); } catch { }
            TxtUpdateProgress.Text = "已取消下载";
            BarUpdateDownload.IsIndeterminate = false;
        }
        catch (Exception ex)
        {
            try { if (File.Exists(partFile)) File.Delete(partFile); } catch { }
            Log.Warn("Update.Download", ex.Message);
            BarUpdateDownload.IsIndeterminate = false;
            TxtUpdateProgress.Text = $"下载失败：{ex.Message}。如无法下载，请挂梯子，或前往官网浏览器下载";
            Toast("一键更新下载失败，请挂梯子或前往官网浏览器下载", true);
        }
        finally
        {
            _updateDownloadCts = null;
            cts.Dispose();
            BtnUpdateGo.Content = "立即一键更新";
            BtnUpdateGo.IsEnabled = true;
            BtnUpdateSkip.IsEnabled = true;
            BtnUpdateLater.IsEnabled = true;
        }
    }

    private static string BuildSilentInstallerArgs()
    {
        var baseArgs = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /CLOSEAPPLICATIONS";
        var currentDir = AppContext.BaseDirectory.TrimEnd('\\', '/');
        if (!string.IsNullOrWhiteSpace(currentDir) && CanWriteDirectory(currentDir))
            return $"{baseArgs} /DIR=\"{currentDir}\"";
        return baseArgs;
    }

    private static bool CanWriteDirectory(string dir)
    {
        try
        {
            var probe = Path.Combine(dir, ".ljc_write_probe_" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void BtnUpdateLater_Click(object? sender, RoutedEventArgs e)
    {
        if (_updateDownloadCts is not null) return;
        UpdateOverlay.IsVisible = false;
    }

    private void BtnUpdateSkip_Click(object? sender, RoutedEventArgs e)
    {
        UpdateOverlay.IsVisible = false;
        if (!string.IsNullOrEmpty(_availableRemoteVersion))
        {
            _settings.LastUpdatePrompt = _availableRemoteVersion;
            SettingsStore.Save();
            Toast($"已忽略 v{_availableRemoteVersion} 启动弹窗（仍可在设置页查看）");
        }
    }

    private async void BtnCheckUpdate_Click(object? sender, RoutedEventArgs e)
    {
        var remote = await CheckUpdatesAsync(silent: false);
        if (!string.IsNullOrEmpty(remote))
            ShowUpdateModal(remote, force: true);
        else if (TxtUpdateBadge.Text == "已是最新")
            Toast($"当前 v{CurrentVersion} 已是最新版本", success: true);
    }

    private static void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { Log.Warn("打开链接失败：" + ex.Message); }
    }

    private void BtnOpenGithub_Click(object? sender, RoutedEventArgs e) => OpenUrl(RepoUrl);

    private const string AuthorUrl = "https://miqwq.com";

    private void BtnOpenAuthor_Click(object? sender, RoutedEventArgs e) => OpenUrl(AuthorUrl);

    private Action? _infoExtraAction;

    private void ShowInfo(string title, string body, string? extraButtonText = null, Action? extraAction = null)
    {
        TxtInfoTitle.Text = title;
        TxtInfoBody.Text = body;
        _infoExtraAction = extraAction;
        BtnInfoExtra.IsVisible = !string.IsNullOrWhiteSpace(extraButtonText) && extraAction is not null;
        BtnInfoExtra.Content = extraButtonText ?? "";
        InfoOverlay.IsVisible = true;
        AnimateIn(InfoOverlay, 8, 200);
    }

    private void BtnInfoExtra_Click(object? sender, RoutedEventArgs e)
    {
        var act = _infoExtraAction;
        InfoOverlay.IsVisible = false;
        _infoExtraAction = null;
        act?.Invoke();
    }

    private void BtnInfoClose_Click(object? sender, RoutedEventArgs e)
    {
        InfoOverlay.IsVisible = false;
        _infoExtraAction = null;
    }

    private void ShowKeyboardHelp_Click(object? sender, RoutedEventArgs e)
    {
        ShowInfo("键盘帮助",
            "为什么投屏窗口中无法输入？\n\n" +
            "Windows 中文输入法会优先拦截字母按键用于组词，导致投屏引擎无法接收输入。\n\n" +
            "使用方法：\n" +
            "1. 输入前按 Shift 或切换至 ENG，保持电脑处于英文输入状态；\n" +
            "2. 如需输入中文，请使用手机端输入法；\n" +
            "3. 部分国产系统会拦截软件模拟按键，可在概览页开启「UHID 键盘」，以物理键盘模式输入。\n\n" +
            "投屏窗口启动时会自动切换为美式键盘（US）布局，不影响电脑其他窗口的输入法。");
    }

    private void ShowTutorial_Click(object? sender, RoutedEventArgs e)
    {
        ShowInfo("新手教程",
            "首次使用步骤：\n\n" +
            "1. 手机端：打开「设置 → 关于手机」，连续点击版本号开启开发者选项，启用「USB 调试」；\n" +
            "2. 国产手机建议同时开启安全调试开关以实现免确认安装与自动授权（小米/红米：USB 安装 + USB 调试（安全设置）；OPPO/一加：禁止权限监控；vivo：USB 安装；华为/荣耀：关闭监控 ADB 安装应用）；\n" +
            "3. 数据线连接电脑，手机弹出「允许 USB 调试」时勾选「始终允许」；无线连接请在手机「无线调试 → 使用配对码配对设备」后，点顶栏设备胶囊展开「无线配对」；\n" +
            "4. 首次连接将提示安装手机助手（约 165 KB）；如手动授权，请在系统「通知使用权」中勾选（若为灰色，先在应用详情右上角「⋮ → 允许受限设置」解锁）；\n" +
            "5. 在概览页点击「开始投屏」，或在应用页左键启动、右键管理应用。\n\n" +
            "文件页支持拖拽上传、面包屑与房子主页键、右键菜单、快捷键（F5 刷新 / Backspace 上级 / F2 重命名 / Delete 删除）以及 Root 文件中转。");
    }

    private void BtnOpenLogs_Click(object? sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", SettingsStore.DirectoryPath) { UseShellExecute = true }); }
        catch (Exception ex) { Log.Warn("打开日志目录失败：" + ex.Message); }
    }

    private void BtnOpenTerminal_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("cmd.exe", "/K cd /d \"" + AppContext.BaseDirectory + "\"")
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex) { Log.Warn("打开终端失败：" + ex.Message); }
    }
}
