using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using Point = System.Windows.Point;

namespace OfficeTouchBar.Infrastructure;

// Observe WM_POINTER before HwndSource's built-in WPF stylus/mouse promotion.
// Windows implicitly captures each touch/pen contact to its down target.
internal sealed class NativeHandwriting : IDisposable
{
    internal const int Down = 0x246, Up = 0x247;
    private const int Update = 0x245, CaptureChanged = 0x24c;
    private readonly nint _hwnd;
    private readonly FrameworkElement _surface;
    private readonly Func<int,int,StylusPointCollection,bool,bool,bool> _deliver;
    private readonly SubclassProc _proc;
    private readonly HashSet<int> _owned = [];
    private bool _installed;

    internal NativeHandwriting(nint hwnd, FrameworkElement surface,
        Func<int,int,StylusPointCollection,bool,bool,bool> deliver)
    {
        _hwnd = hwnd;
        _surface = surface;
        _deliver = deliver;
        _proc = OnMessage;
        _installed = SetWindowSubclass(hwnd, _proc, 1, 0);
        if (!_installed) DiagnosticLog.Write("WM_POINTER subclass unavailable; using WPF input");
    }

    private nint OnMessage(nint hwnd, uint msg, nint wp, nint lp, nuint sub, nuint data)
    {
        if (msg is Down or Update or Up or CaptureChanged)
        {
            int id = (int)((long)wp & 0xffff);
            bool owned = _owned.Contains(id);
            try
            {
                if (msg == CaptureChanged && owned)
                {
                    _owned.Remove(id);
                    _deliver(id, Up, new(), false, true);
                    return 0;
                }
                if (msg == Down || (owned && msg is Update or Up))
                {
                    bool valid = GetPointerInfo((uint)id, out var info);
                    if (valid && info.Type is 2 or 3)
                    {
                        var points = ReadPoints(info, out var inverted);
                        bool consumed = _deliver(id, (int)msg, points, inverted, (info.Flags & 0x8000) != 0);
                        if (msg == Down && consumed) _owned.Add(id);
                        if (msg == Up || (info.Flags & 0x8000) != 0) _owned.Remove(id);
                        if (consumed || owned) return 0;
                    }
                    else if (owned)
                    {
                        if (msg == Up) { _owned.Remove(id); _deliver(id, Up, new(), false, true); }
                        return 0;
                    }
                }
            }
            catch (Exception ex)
            {
                DiagnosticLog.Write($"WM_POINTER {msg:X} failed: {ex.Message}");
                if (owned) return 0;
            }
        }
        return DefSubclassProc(hwnd, msg, wp, lp);
    }

    private StylusPointCollection ReadPoints(PointerInfo current, out bool inverted)
    {
        var points = new StylusPointCollection();
        // Convert screen pixels to local DIPs once per batch (including mixed DPI).
        var origin = _surface.PointFromScreen(new Point(0, 0));
        var next = _surface.PointFromScreen(new Point(1, 1));
        void Add(PointerInfo sample, float pressure = 0.5f)
        {
            var x = sample.Pixel.X * (next.X - origin.X) + origin.X;
            var y = sample.Pixel.Y * (next.Y - origin.Y) + origin.Y;
            points.Add(new StylusPoint(x, y, pressure));
        }
        inverted = false;
        uint count = Math.Clamp(current.History, 1u, 4096u);
        if (current.Type == 3)
        {
            var pen = new PenInfo[count];
            if (GetPointerPenInfoHistory(current.Id, ref count, pen) && count > 0)
            {
                inverted = (pen[0].Flags & 6) != 0;
                for (int i = (int)count - 1; i >= 0; --i)
                    Add(pen[i].Info, (pen[i].Mask & 1) != 0 ? Math.Min(1024u, pen[i].Pressure)/1024f : 0.5f);
                return points;
            }
        }
        else if (count > 1)
        {
            var history = new PointerInfo[count];
            if (GetPointerInfoHistory(current.Id, ref count, history))
            {
                for (int i = (int)count - 1; i >= 0; --i) Add(history[i]);
                if (points.Count > 0) return points;
            }
        }
        Add(current);
        return points;
    }

    public void Dispose()
    {
        if (_installed) RemoveWindowSubclass(_hwnd, _proc, 1);
        _installed = false;
        _owned.Clear();
        GC.KeepAlive(_proc);
    }

    [StructLayout(LayoutKind.Sequential)] private struct XY { public int X,Y; }
    [StructLayout(LayoutKind.Sequential)] private struct PointerInfo
    {
        public uint Type,Id,Frame,Flags;
        public nint Source,Target;
        public XY Pixel,Himetric,RawPixel,RawHimetric;
        public uint Time,History;
        public int InputData;
        public uint Keys;
        public ulong PerformanceCount;
        public int ButtonChange;
    }
    [StructLayout(LayoutKind.Sequential)] private struct PenInfo
    { public PointerInfo Info; public uint Flags,Mask,Pressure,Rotation; public int TiltX,TiltY; }
    private delegate nint SubclassProc(nint hwnd,uint msg,nint wp,nint lp,nuint sub,nuint data);
    [DllImport("comctl32")] private static extern bool SetWindowSubclass(nint hwnd, SubclassProc cb, nuint id, nuint data);
    [DllImport("comctl32")] private static extern bool RemoveWindowSubclass(nint hwnd, SubclassProc cb, nuint id);
    [DllImport("comctl32")] private static extern nint DefSubclassProc(nint hwnd,uint msg,nint wp,nint lp);
    [DllImport("user32")] private static extern bool GetPointerInfo(uint id,out PointerInfo info);
    [DllImport("user32")] private static extern bool GetPointerInfoHistory(uint id,ref uint count,[Out] PointerInfo[] info);
    [DllImport("user32")] private static extern bool GetPointerPenInfoHistory(uint id,ref uint count,[Out] PenInfo[] info);
}
