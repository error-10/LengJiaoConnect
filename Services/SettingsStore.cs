using System.IO;
using System.Text.Json;

namespace LengJiaoConnect.Services;

public sealed class AppSettings
{
    public int Quality { get; set; } = 1;
    public bool CastAudio { get; set; } = true;
    public bool CastControl { get; set; } = true;
    public bool CastUhidKeyboard { get; set; }
    public bool CastScreenOff { get; set; }

    public bool SyncClipboard { get; set; } = true;
    public bool SyncNotifications { get; set; } = true;
    public bool SyncApps { get; set; } = true;
    public bool SyncSms { get; set; } = true;

    public bool AutoReconnect { get; set; } = true;
    public bool AutoStart { get; set; }
    public bool ShowHiddenFiles { get; set; }
    public bool UseRoot { get; set; }

    /// <summary>主题模式：Auto（按时间自动切换）/ Light / Dark。</summary>
    public string ThemeMode { get; set; } = "Auto";

    /// <summary>自动浅色起始小时（含），默认 6 点。</summary>
    public int LightStartHour { get; set; } = 6;

    /// <summary>自动浅色结束小时（不含），默认 18 点。</summary>
    public int LightEndHour { get; set; } = 18;

    /// <summary>SukiUI 背景样式：GradientSoft / Gradient / Bubble / Flat。</summary>
    public string BackgroundStyle { get; set; } = "GradientSoft";

    /// <summary>手机通知优先通过 Windows 原生通知中心推送，失败时自动降级桌面浮窗。</summary>
    public bool UseWindowsNativeNotifications { get; set; } = true;

    /// <summary>收到手机通知时识别到短信验证码则自动复制到剪贴板。</summary>
    public bool AutoCopyNotificationCode { get; set; } = true;

    /// <summary>上次连接的无线设备地址（ip:port），用于记录随机无线调试端口。</summary>
    public string LastEndpoint { get; set; } = "";

    /// <summary>已忽略启动提示的版本号，避免对同一版本重复弹窗。</summary>
    public string LastUpdatePrompt { get; set; } = "";
}

public static class SettingsStore
{
    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static string DirectoryPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LengJiaoConnect");

    public static string FilePath { get; } = Path.Combine(DirectoryPath, "settings.json");

    public static AppSettings Current { get; private set; } = new();

    public static void Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return;
            var json = File.ReadAllText(FilePath);
            Current = JsonSerializer.Deserialize<AppSettings>(json) ?? new AppSettings();
        }
        catch (Exception ex)
        {
            Log.Error("Settings.Load", ex);
            Current = new AppSettings();
        }
    }

    public static void Save()
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(DirectoryPath);
                var tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(Current, Options));
                File.Move(tmp, FilePath, true);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Settings.Save", ex);
        }
    }
}
