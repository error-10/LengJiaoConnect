using System;
using System.Diagnostics;
using System.Threading;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using Avalonia.Threading;
using LengJiaoConnect.Services;

namespace LengJiaoConnect;

public partial class App : Application
{
    private static Mutex? _mutex;

    public static void ReleaseSingleInstanceMutex()
    {
        try
        {
            _mutex?.ReleaseMutex();
        }
        catch { }
        try
        {
            _mutex?.Dispose();
            _mutex = null;
        }
        catch { }
    }

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        _mutex = new Mutex(true, @"Local\LengJiaoConnect.SingleInstance", out bool isFirst);
        if (!isFirst)
        {
            ActivateExisting();
            Environment.Exit(0);
            return;
        }

        Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            Log.Fatal("UI 未处理异常", e.Exception);
            e.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Log.Fatal("域未处理异常", e.ExceptionObject as Exception ?? new Exception(e.ExceptionObject?.ToString() ?? "未知域异常"));

        SettingsStore.Load();
        ApplyThemeFromSettings();

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = new MainWindow();

        base.OnFrameworkInitializationCompleted();
    }

    public static ThemeVariant ResolveTargetTheme(AppSettings s, DateTime now)
    {
        if (string.Equals(s.ThemeMode, "Light", StringComparison.OrdinalIgnoreCase))
            return ThemeVariant.Light;
        if (string.Equals(s.ThemeMode, "Dark", StringComparison.OrdinalIgnoreCase))
            return ThemeVariant.Dark;

        var start = Math.Clamp(s.LightStartHour, 0, 23);
        var end = Math.Clamp(s.LightEndHour, 0, 24);
        var h = now.Hour;
        var isLight = start < end ? (h >= start && h < end) : (h >= start || h < end);
        return isLight ? ThemeVariant.Light : ThemeVariant.Dark;
    }

    public static void ApplyThemeFromSettings()
    {
        try
        {
            var theme = SukiUI.SukiTheme.GetInstance();
            var target = ResolveTargetTheme(SettingsStore.Current, DateTime.Now);
            if (theme.ActiveBaseTheme != target)
                theme.ChangeBaseTheme(target);
        }
        catch (Exception ex)
        {
            Log.Warn("应用主题失败：" + ex.Message);
        }
    }

    private static void ActivateExisting()
    {
        try
        {
            var hwnd = Native.FindWindowW(null, "棱角互联");
            if (hwnd != IntPtr.Zero)
            {
                Native.ShowWindow(hwnd, 9);
                Native.SetForegroundWindow(hwnd);
                return;
            }
            foreach (var p in Process.GetProcessesByName("LengJiaoConnect"))
            {
                if (p.Id == Environment.ProcessId || p.MainWindowHandle == IntPtr.Zero) continue;
                Native.ShowWindow(p.MainWindowHandle, 9);
                Native.SetForegroundWindow(p.MainWindowHandle);
                break;
            }
        }
        catch (Exception ex) { Log.Warn("激活已有窗口失败：" + ex.Message); }
    }

    private static class Native
    {
        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        public static extern IntPtr FindWindowW(string? lpClassName, string? lpWindowName);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        public static extern bool SetForegroundWindow(IntPtr hWnd);
    }
}
