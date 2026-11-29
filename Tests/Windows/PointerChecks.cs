using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using OfficeTouchBar;
using System.Windows.Media;

internal static class PointerChecks
{
    [StructLayout(LayoutKind.Sequential)] private struct XY { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct Box { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)] private struct Info
    {
        public uint Type, Id, Frame, Flags;
        public nint Source, Target;
        public XY Pixel, Himetric, RawPixel, RawHimetric;
        public uint Time, History;
        public int Data;
        public uint Keys;
        public ulong Perf;
        public int Button;
    }
    [StructLayout(LayoutKind.Sequential)] private struct Pen { public Info Info; public uint Flags, Mask, Pressure, Rotation; public int TiltX, TiltY; }
    [StructLayout(LayoutKind.Sequential)] private struct Touch { public Info Info; public uint Flags, Mask; public Box Area, Raw; public uint Angle, Pressure; }
    [StructLayout(LayoutKind.Explicit)] private struct Payload
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public Pen Pen;
        [FieldOffset(8)] public Touch Touch;
    }
    [DllImport("user32", SetLastError=true)] private static extern nint CreateSyntheticPointerDevice(uint type, uint count, uint feedback);
    [DllImport("user32", SetLastError=true)] private static extern bool InjectSyntheticPointerInput(nint device, ref Payload input, uint count);
    [DllImport("user32")] private static extern void DestroySyntheticPointerDevice(nint device);
    [DllImport("user32")] private static extern nint WindowFromPoint(XY point);

    private static void Pump(int millis)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(millis) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    internal static void Run(bool pen)
    {
        uint type = pen ? 3u : 2u;
        // Register before WPF opens its target so the tablet collection includes this device.
        nint device = CreateSyntheticPointerDevice(type, 1, 3);
        if (device == 0) throw new System.ComponentModel.Win32Exception();
        var ink = new InkOverlayWindow { Width = 750, Height = 430, Left = 50, Top = 50 };
        try
        {
            ink.ConfigureTool(PointerTool.Pen, Colors.Red);
            ink.Show();
            ink.Activate();
            ink.UpdateLayout();
            Pump(180);
            var canvas = (InkCanvas)ink.FindName("InkSurface");
            var preview = (InkPresenter)ink.FindName("HandwritingPreview");
            void Send(int x, int y, uint flags)
            {
                var pt = canvas.PointToScreen(new Point(x, y));
                var pixel = new XY { X = (int)pt.X, Y = (int)pt.Y };
                if (flags == 0x10006 && WindowFromPoint(pixel) != ink.Handle)
                    throw new InvalidOperationException($"Test canvas is not the down target at {pixel.X},{pixel.Y}");
                var info = new Info { Type = type, Id = 1, Flags = flags, Pixel = pixel };
                var input = new Payload { Type = type };
                if (pen) input.Pen = new Pen { Info = info, Mask = 1, Pressure = 650 };
                else input.Touch = new Touch { Info = info, Mask = 1, Area = new Box { L=pixel.X-2, T=pixel.Y-2, R=pixel.X+2, B=pixel.Y+2 } };
                if (!InjectSyntheticPointerInput(device, ref input, 1)) throw new System.ComponentModel.Win32Exception();
                Pump(3);
            }
            const int steps = 450;
            Point Curve(int i, int stroke)
            {
                double angle = 6 * Math.PI * i / steps;
                return new Point(Math.Round(370 + 305 * Math.Sin(angle)),
                    Math.Round(205 + 135 * Math.Sin(2 * angle + 0.15 * stroke) + 30 * Math.Sin(angle)));
            }
            for (int stroke = 0; stroke != 2; ++stroke)
            {
                ink.Activate();
                Pump(30);
                for (int i = 0; i <= steps; ++i)
                {
                    var point = Curve(i, stroke);
                    Send((int)point.X, (int)point.Y, i == 0 ? 0x10006u : 0x20006u);
                    if (i == steps/2)
                    {
                        Pump(360);
                        if (!ink.HasActiveContact || preview.Strokes.Count < 2 || canvas.Strokes.Count != stroke)
                            throw new Exception("Long curve lost its live preview or ended during a pause");
                        ink.ConfigureTool(PointerTool.Pen, Colors.Blue, 5);
                    }
                }
                var end = Curve(steps, stroke);
                Send((int)end.X, (int)end.Y, 0x40000);
                Pump(70);
            }
            var page = ink.CapturePage();
            using var stream = new System.IO.MemoryStream();
            page.Strokes.Save(stream);
            stream.Position = 0;
            var restored = new System.Windows.Ink.StrokeCollection(stream);
            if (restored.Count != 2 || restored[0].DrawingAttributes.Color != Colors.Red || restored[1].DrawingAttributes.Color != Colors.Blue)
                throw new Exception($"Expected two separate strokes with fixed colors; got {restored.Count}");
            for (int index = 0; index < restored.Count; ++index)
            {
                var saved = restored[index].StylusPoints;
                var expected = Enumerable.Range(0, steps+1).Select(i => Curve(i, index)).ToArray();
                double length = 0, worst = 0;
                for (int i = 1; i < expected.Length; ++i) length += (expected[i] - expected[i-1]).Length;
                int cursor = 0;
                foreach (var point in expected)
                {
                    while (cursor + 1 < saved.Count && (saved[cursor+1].ToPoint()-point).Length <= (saved[cursor].ToPoint()-point).Length)
                        ++cursor;
                    worst = Math.Max(worst, (saved[cursor].ToPoint()-point).Length);
                }
                Console.WriteLine($"  {(pen ? "pen" : "touch")} curve {index+1}: path {length:F0} DIP, saved {saved.Count} samples, max ordered deviation {worst:F2} DIP");
                if (saved.Count < steps * 0.97 || worst > 4 || preview.Strokes.Count != 0)
                    throw new Exception("Long curve lost path samples, reversed direction or failed to commit");
            }
        }
        finally { DestroySyntheticPointerDevice(device); ink.Close(); }
    }
}
