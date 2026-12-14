using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace LengJiaoConnect.Services;

/// <summary>
/// 基于 ADB shell (UID 2000) app_process 的真·双向剪贴板桥接服务。
/// 绕过 Android 10+ 后台应用无法读取剪贴板的限制，事件驱动零轮询。
/// </summary>
public sealed class ClipboardBridgeService : IDisposable
{
    private const string RemoteTmpApk = "/data/local/tmp/ljc_clip.apk";

    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly SemaphoreSlim _lifeLock = new(1, 1);
    private Process? _process;
    private StreamWriter? _stdin;
    private CancellationTokenSource? _cts;
    private volatile bool _ready;
    private volatile string _mode = "";
    private volatile int _uid = -1;
    private volatile bool _disposed;

    public bool IsReady => _ready && _process is { HasExited: false };
    public string Mode => _mode;
    public int Uid => _uid;

    public event Action<string>? ClipboardReceived;
    public event EventHandler? Disconnected;

    public async Task<bool> StartAsync(string serial, string localApkPath, CancellationToken ct = default)
    {
        if (_disposed || string.IsNullOrWhiteSpace(serial)) return false;

        await _lifeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            StopCore();

            if (!File.Exists(localApkPath))
            {
                Log.Warn("ClipBridge", "找不到本地助手 APK：" + localApkPath);
                return false;
            }

            // 清理手机上可能残留的旧 ClipBridge 进程（防止旧版 uid=0 残留进程污染剪贴板）
            await Adb.ShellAsync(serial, "pkill -f com.lengjiao.helper.ClipBridge 2>/dev/null || true", 4000, ct)
                .ConfigureAwait(false);

            // 推送最新内置 APK 到 /data/local/tmp（约 165 KB），确保始终包含最新 ClipBridge 类
            var pushed = await Adb.PushAsync(serial, localApkPath, RemoteTmpApk, ct).ConfigureAwait(false);
            if (!pushed.Ok)
            {
                Log.Warn("ClipBridge", "推送 ClipBridge APK 失败：" + pushed.Best);
                return false;
            }

            var psi = new ProcessStartInfo
            {
                FileName = Adb.AdbPath,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            // 若 adbd 运行在 root (uid=0，如 KernelSU / adb root)，Android 会拦截 root 读后台剪贴板，
            // 必须主动降权到 uid=2000 (com.android.shell) 运行，普通免 Root 机型本身即是 uid=2000 直接运行。
            var launchCmd =
                $"if [ \"$(id -u)\" = \"0\" ]; then " +
                $"su 2000 -c 'CLASSPATH={RemoteTmpApk} app_process / com.lengjiao.helper.ClipBridge'; " +
                $"else " +
                $"CLASSPATH={RemoteTmpApk} app_process / com.lengjiao.helper.ClipBridge; " +
                $"fi";

            psi.ArgumentList.Add("-s");
            psi.ArgumentList.Add(serial);
            psi.ArgumentList.Add("shell");
            psi.ArgumentList.Add(launchCmd);

            var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
            if (!proc.Start())
            {
                Log.Warn("ClipBridge", "无法启动 app_process 剪贴板桥");
                return false;
            }

            _process = proc;
            _stdin = new StreamWriter(proc.StandardInput.BaseStream, new UTF8Encoding(false))
            {
                AutoFlush = true,
                NewLine = "\n"
            };
            _cts = new CancellationTokenSource();

            var readyTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _ = Task.Run(() => ReadLoopAsync(proc, readyTcs, _cts.Token));
            _ = Task.Run(() => ReadErrorLoopAsync(proc, _cts.Token));

            var completed = await Task.WhenAny(readyTcs.Task, Task.Delay(5000, ct)).ConfigureAwait(false);
            var ok = completed == readyTcs.Task && await readyTcs.Task.ConfigureAwait(false);
            if (!ok)
            {
                Log.Warn("ClipBridge", "ClipBridge 未在超时内就绪");
                StopCore();
                return false;
            }

            Log.Info("ClipBridge", $"已就绪（{serial} · 模式 {_mode} · uid={_uid}）");
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn("ClipBridge", "启动失败：" + ex.Message);
            StopCore();
            return false;
        }
        finally
        {
            _lifeLock.Release();
        }
    }

    private async Task ReadLoopAsync(Process proc, TaskCompletionSource<bool> readyTcs, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested && !proc.HasExited)
            {
                var line = await proc.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false);
                if (line is null) break;
                line = line.Trim();
                if (line.Length == 0 || !line.StartsWith('{')) continue;

                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var root = doc.RootElement;
                    if (!root.TryGetProperty("t", out var tp)) continue;
                    switch (tp.GetString())
                    {
                        case "ready":
                            _mode = root.TryGetProperty("mode", out var mp) ? (mp.GetString() ?? "event") : "event";
                            _uid = root.TryGetProperty("uid", out var up) && up.TryGetInt32(out var uidVal) ? uidVal : -1;
                            _ready = true;
                            readyTcs.TrySetResult(true);
                            break;
                        case "clip":
                            if (root.TryGetProperty("text", out var txt))
                            {
                                var val = txt.GetString();
                                if (!string.IsNullOrEmpty(val))
                                    ClipboardReceived?.Invoke(val);
                            }
                            break;
                        case "err":
                            var msg = root.TryGetProperty("msg", out var ep) ? ep.GetString() : "unknown";
                            Log.Warn("ClipBridge", "设备端报告异常：" + msg);
                            if (!_ready) readyTcs.TrySetResult(false);
                            break;
                    }
                }
                catch (Exception ex)
                {
                    Log.Warn("ClipBridge.Parse", ex.Message);
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log.Warn("ClipBridge.Read", ex.Message);
        }
        finally
        {
            var wasReady = _ready;
            _ready = false;
            readyTcs.TrySetResult(false);
            if (wasReady && !ct.IsCancellationRequested && !_disposed)
            {
                Log.Warn("ClipBridge", "通道已断开，将等待重连");
                Disconnected?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    private static async Task ReadErrorLoopAsync(Process proc, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested && !proc.HasExited)
            {
                var line = await proc.StandardError.ReadLineAsync(ct).ConfigureAwait(false);
                if (line is null) break;
                if (!string.IsNullOrWhiteSpace(line))
                    Log.Warn("ClipBridge.Err", line);
            }
        }
        catch { }
    }

    public async Task<bool> SendClipAsync(string text, CancellationToken ct = default)
    {
        if (!IsReady || _stdin is null) return false;
        var json = JsonSerializer.Serialize(new { t = "clip", text });
        var entered = false;
        try
        {
            await _sendLock.WaitAsync(ct).ConfigureAwait(false);
            entered = true;
            if (!IsReady || _stdin is null) return false;
            await _stdin.WriteLineAsync(json.AsMemory(), ct).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn("ClipBridge.Send", ex.Message);
            return false;
        }
        finally
        {
            if (entered) _sendLock.Release();
        }
    }

    public void Stop()
    {
        _lifeLock.Wait();
        try { StopCore(); }
        finally { _lifeLock.Release(); }
    }

    private void StopCore()
    {
        _ready = false;
        _mode = "";
        try { _cts?.Cancel(); } catch { }
        try { _stdin?.Dispose(); } catch { }
        _stdin = null;
        if (_process != null)
        {
            try { if (!_process.HasExited) _process.Kill(entireProcessTree: true); } catch { }
            try { _process.Dispose(); } catch { }
            _process = null;
        }
        try { _cts?.Dispose(); } catch { }
        _cts = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopCore();
        _sendLock.Dispose();
        _lifeLock.Dispose();
    }
}
