using System;
using Microsoft.Toolkit.Uwp.Notifications;

namespace LengJiaoConnect.Services;

/// <summary>
/// Windows 10/11 原生通知中心封装（基于 Microsoft.Toolkit.Uwp.Notifications）。
/// 支持非打包桌面程序直接投递至系统通知中心、遵守专注助手/勿扰模式，点击可唤起主窗口。
/// </summary>
public static class WindowsNotificationService
{
    private static bool _initialized;

    public static event Action? Activated;

    public static void Initialize()
    {
        if (_initialized || !OperatingSystem.IsWindows()) return;
        _initialized = true;
        try
        {
            ToastNotificationManagerCompat.OnActivated += _ =>
            {
                try { Activated?.Invoke(); }
                catch (Exception ex) { Log.Warn("WinToast.Activated", ex.Message); }
            };
        }
        catch (Exception ex)
        {
            Log.Warn("WinToast.Init", ex.Message);
        }
    }

    public static bool TryShow(string app, string title, string body, string? copiedCode = null)
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            Initialize();
            var builder = new ToastContentBuilder()
                .AddText(string.IsNullOrWhiteSpace(title) ? (string.IsNullOrWhiteSpace(app) ? "手机通知" : app) : title);

            if (!string.IsNullOrWhiteSpace(body))
                builder.AddText(body);

            if (!string.IsNullOrWhiteSpace(copiedCode))
                builder.AddText($"已自动复制验证码：{copiedCode}");

            var attribution = string.IsNullOrWhiteSpace(app) ? "棱角互联" : $"来自 {app}";
            builder.AddAttributionText(attribution);
            builder.Show();
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn("WinToast.Show", ex.Message);
            return false;
        }
    }
}
