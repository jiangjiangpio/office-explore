using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using System.Text;
using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using OfficeTouchBar.Models;

namespace OfficeTouchBar.Infrastructure;

// New requests apply the topology directly. Keep the journal reader for older installations.
internal sealed class DisplaySwitchService : IDisposable
{
    internal sealed record OwnedProcess(int Pid, long StartedUtcTicks, string Path, DateTime CleanupAtUtc);
    private readonly string _path;
    private readonly string _journal;
    private readonly List<OwnedProcess> _owned = [];
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(15) };
    private DateTime? _startupAt;
    private bool _disposed;
    internal Func<DateTime> UtcNow { get; set; } = () => DateTime.UtcNow;
    internal Func<int> ApplyClone { get; set; } = () => SetDisplayConfig(0, 0, 0, 0, 0x82); // SDC_APPLY | SDC_TOPOLOGY_CLONE
    [DllImport("user32")] private static extern int SetDisplayConfig(uint paths, nint pathData, uint modes, nint modeData, uint flags);
    internal Func<OwnedProcess, bool> StopOwned { get; set; } = StopVerifiedProcess;

    internal DisplaySwitchService(string? journal = null)
    {
        _path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "DisplaySwitch.exe");
        _journal = journal ?? Path.Combine(AppSettings.DirectoryPath, "display-switch-processes.json");
        try
        {
            if (File.Exists(_journal))
                _owned.AddRange((JsonSerializer.Deserialize<List<OwnedProcess>>(File.ReadAllText(_journal)) ?? [])
                    .Where(p => string.Equals(p.Path, _path, StringComparison.OrdinalIgnoreCase)));
        }
        catch (Exception ex) { DiagnosticLog.Write($"display journal read failed: {ex.Message}"); }
        _timer.Tick += (_, _) => Tick();
    }

    internal void Start(bool switchOnStartup)
    {
        // Let the login desktop and display driver settle. One request per login,
        // never periodically override a display mode subsequently chosen by the user.
        _startupAt = switchOnStartup ? UtcNow().AddSeconds(20) : null;
        _timer.Start();
        Tick();
    }

    internal void Tick()
    {
        if (_disposed) return;
        if (_startupAt is { } due && UtcNow() >= due)
        {
            _startupAt = null;
            DiagnosticLog.Write(SwitchToDuplicate());
        }
        Cleanup(false);
    }

    internal void CancelStartup() => _startupAt = null;

    internal string SwitchToDuplicate()
    {
        try
        {
            _startupAt = null; // A manual request also satisfies a pending startup request.
            var error = ApplyClone();
            if (error != 0) throw new Win32Exception(error, $"Windows 错误 {error}：{new Win32Exception(error).Message}");
            return "Windows 已应用复制显示设置。";

        }
        catch (Exception ex)
        {
            DiagnosticLog.Write($"display clone failed: {ex}");
            return "显示切换失败：" + ex.Message;
        }
    }

    internal string Cleanup(bool immediate)
    {
        if (_owned.Count == 0) return "没有本应用登记的旧版显示切换进程需要清理。";
        string? failure = null;
        var count = 0;
        foreach (var owned in _owned.ToArray())
        {
            if (!immediate && UtcNow() < owned.CleanupAtUtc) continue;
            try
            {
                if (!StopOwned(owned)) continue;
                _owned.Remove(owned);
                count++;
            }
            catch (Exception ex) { failure = $"PID {owned.Pid}：{ex.Message}"; DiagnosticLog.Write($"display cleanup {failure}"); }
        }
        if (count > 0) SaveJournal();
        return _owned.Count == 0 ? "本应用启动的显示切换进程已清理完毕（或已自行退出）。"
            : "部分显示切换进程尚未清理，稍后会重试。" + failure;
    }

    internal static bool Matches(OwnedProcess expected, int pid, long started, string? path) =>
        expected.Pid == pid && expected.StartedUtcTicks == started
        && string.Equals(expected.Path, path, StringComparison.OrdinalIgnoreCase);

    private static bool StopVerifiedProcess(OwnedProcess owned)
    {
        // Pin this PID with a query-only handle first. A recycled PID never needs
        // terminate access, and cannot be recycled while we hold this handle.
        const uint query = 0x1000, synchronize = 0x100000, terminate = 1;
        using var identity = OpenProcess(query | synchronize, false, owned.Pid);
        if (identity.IsInvalid)
        {
            int error = Marshal.GetLastWin32Error();
            if (error == 87) return true;
            throw new Win32Exception(error);
        }
        if (WaitForSingleObject(identity, 0) == 0) return true;
        var path = new StringBuilder(1024);
        int size = path.Capacity;
        if (!QueryFullProcessImageName(identity, 0, path, ref size) ||
            !GetProcessTimes(identity, out long created, out _, out _, out _))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        if (!Matches(owned, owned.Pid, DateTime.FromFileTimeUtc(created).Ticks, path.ToString())) return true;
        using var killer = OpenProcess(terminate, false, owned.Pid);
        if (killer.IsInvalid || !TerminateProcess(killer, 0))
        {
            int error = Marshal.GetLastWin32Error();
            if (WaitForSingleObject(identity, 0) == 0) return true;
            throw new Win32Exception(error);
        }
        return WaitForSingleObject(identity, 100) == 0;
    }

    [DllImport("kernel32", SetLastError = true)] private static extern SafeProcessHandle OpenProcess(uint rights, bool inherit, int pid);
    [DllImport("kernel32")] private static extern uint WaitForSingleObject(SafeProcessHandle process, uint timeout);
    [DllImport("kernel32", SetLastError = true)] private static extern bool GetProcessTimes(SafeProcessHandle process, out long created, out long exited, out long kernel, out long user);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, StringBuilder path, ref int size);
    [DllImport("kernel32", SetLastError = true)] private static extern bool TerminateProcess(SafeProcessHandle process, uint code);

    private void SaveJournal()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_journal)!);
            File.WriteAllText(_journal + ".tmp", JsonSerializer.Serialize(_owned));
            File.Move(_journal + ".tmp", _journal, true);
        }
        catch (Exception ex) { DiagnosticLog.Write($"display journal save failed: {ex.Message}"); }
    }

    public void Dispose()
    {
        _disposed = true;
        _timer.Stop();
        // App exit cancels its timer; clean its utility now instead of leaving
        // an orphan until the next login. Failed cleanup stays in the journal.
        Cleanup(true);
    }
}
