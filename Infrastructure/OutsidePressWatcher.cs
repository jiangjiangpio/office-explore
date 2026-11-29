using System.Runtime.InteropServices;

namespace OfficeTouchBar.Infrastructure;

// Only armed after a toolbar press. Observe button-down before controls resize
// the popover or restore focus to PowerPoint. Never consume or replay input.
internal sealed class OutsidePressWatcher : IDisposable
{
    private delegate nint MouseProc(int code, nint message, nint data);
    private readonly MouseProc _callback;
    private nint _hook;
    internal OutsidePressWatcher(nint toolbar, Action outside)
    {
        _callback = (code, message, data) =>
        {
            try
            {
                if (code >= 0 && (int)message is 0x201 or 0x204 or 0x207 or 0x20B)
                {
                    var point = Marshal.PtrToStructure<System.Drawing.Point>(data);
                    if (WindowFromPoint(point) != toolbar) outside();
                }
            }
            catch (Exception ex) { DiagnosticLog.Write($"outside press: {ex.Message}"); }
            return CallNextHookEx(0, code, message, data);
        };
        _hook = SetWindowsHookEx(14, _callback, GetModuleHandle(null), 0);
        if (_hook == 0) DiagnosticLog.Write($"outside press hook failed: {Marshal.GetLastWin32Error()}");
    }
    public void Dispose()
    {
        if (_hook != 0) UnhookWindowsHookEx(_hook);
        _hook = 0;
        GC.KeepAlive(_callback);
    }
    [DllImport("kernel32", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandle(string? name);
    [DllImport("user32", SetLastError = true)] private static extern nint SetWindowsHookEx(int type, MouseProc callback, nint module, uint thread);
    [DllImport("user32")] private static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32")] private static extern nint CallNextHookEx(nint hook, int code, nint message, nint data);
    [DllImport("user32")] private static extern nint WindowFromPoint(System.Drawing.Point point);
}
