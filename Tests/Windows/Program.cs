using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Ink;
using System.Windows.Media;
using OfficeTouchBar;

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        if (Environment.GetCommandLineArgs().Contains("--shutdown-only"))
            return CheckBackgroundShutdown();
        if (Environment.GetCommandLineArgs().Contains("--feedback-only"))
            return CheckFeedback();
        var passed = 0;
        var failed = 0;
        void Check(string name, Action test)
        {
            try { test(); Console.WriteLine($"PASS {name}"); passed++; }
            catch (Exception ex) { Console.WriteLine($"FAIL {name}: {ex}"); failed++; }
        }
        foreach (var tool in Enum.GetValues<PointerTool>())
        Check($"{tool}: suspend hides native ink, blocks revival and restores tool/strokes", () =>
        {
            var ink = new InkOverlayWindow();
            try
            {
                ink.ConfigureTool(tool, Colors.Red, 4);
                var surface = (InkCanvas)ink.FindName("InkSurface");
                surface.Strokes.Add(new Stroke(new StylusPointCollection([
                    new StylusPoint(10, 10), new StylusPoint(30, 30)])));
                var mode = surface.EditingMode;
                var inverted = surface.EditingModeInverted;
                var transparent = ink.IsInputTransparent;
                var width = surface.DefaultDrawingAttributes.Width;
                ink.Show();
                surface.CaptureMouse();
                using (ink.SuspendInput("regression exit"))
                {
                    Assert(!ink.IsVisible && ink.IsInputTransparent);
                    Assert(surface.EditingMode == InkCanvasEditingMode.None);
                    Assert(surface.EditingModeInverted == InkCanvasEditingMode.None);
                    Assert(!ink.HasActiveContact);
                    Assert(!surface.IsMouseCaptured && !surface.IsStylusCaptured);
                    using (ink.SuspendInput("regression nested prompt")) { }
                    ink.Place(0, new Rect(0, 0, 100, 100), true);
                    ink.RaiseAboveTarget();
                    Assert(!ink.IsVisible && ink.IsInputTransparent);
                    Assert(surface.Strokes.Count == 1);
                }
                Assert(!ink.IsVisible); // Visibility must be approved by a fresh snapshot.
                Assert(surface.EditingMode == mode && surface.EditingModeInverted == inverted);
                Assert(ink.IsInputTransparent == transparent);
                Assert(surface.DefaultDrawingAttributes.Width == width && surface.Strokes.Count == 1);
                ink.Show();
                Assert(ink.IsVisible);
            }
            finally { ink.Close(); }
        });
        Check("suspension survives exceptions, repeated disposal and window shutdown", () =>
        {
            var ink = new InkOverlayWindow();
            try
            {
                ink.ConfigureTool(PointerTool.Highlighter, Colors.Blue, 6);
                var lease = ink.SuspendInput("exception path");
                try { using (lease) { throw new InvalidOperationException("test"); } }
                catch (InvalidOperationException) { }
                lease.Dispose();
                var surface = (InkCanvas)ink.FindName("InkSurface");
                Assert(surface.DefaultDrawingAttributes.IsHighlighter);
                Assert(surface.DefaultDrawingAttributes.Color == Colors.Blue);
                using var shutdownLease = ink.SuspendInput("shutdown path");
                ink.Close();
            }
            finally { ink.Close(); }
        });
        foreach (var action in new[] { "keep", "discard", "close", "escape" })
        Check($"explicit exit confirmation: {action}", () =>
        {
            var prompt = new InkRetentionWindow("regression.pptx", "zh-CN", allowCancel: true);
            try
            {
                Assert(prompt.KeepButton.Content!.ToString() == "保留(K)" && prompt.DiscardButton.Content!.ToString() == "放弃(D)");
                if (action == "escape")
                {
                    var handle = new System.Windows.Interop.WindowInteropHelper(prompt).EnsureHandle();
                    prompt.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,
                        System.Windows.Interop.HwndSource.FromHwnd(handle), 0, Key.Escape)
                        { RoutedEvent = Keyboard.PreviewKeyDownEvent });
                }
                else if (action == "close") Click(prompt.CloseButton);
                else Click(action switch
                {
                    "keep" => prompt.KeepButton,
                    _ => prompt.DiscardButton
                });
                Assert(prompt.Cancelled == (action is "cancel" or "close" or "escape"));
                Assert(prompt.KeepInk == (action != "discard"));
            }
            finally { prompt.Close(); }
        });
        Check("already ended slideshow keeps ink on close without offering cancel", () =>
        {
            var prompt = new InkRetentionWindow("ended.pptx", "zh-CN");
            try
            {
                Click(prompt.CloseButton);
                Assert(!prompt.Cancelled && prompt.KeepInk);
            }
            finally { prompt.Close(); }
        });
        Check("highlight setting persists, default migrates on, sidebar stays bright across tool selection", () =>
        {
            var path = System.IO.Path.GetTempFileName();
            var toolbar = new OverlayWindow();
            try
            {
                System.IO.File.WriteAllText(path, "{\"SettingsVersion\":2}");
                var settings = OfficeTouchBar.Models.AppSettings.Load(path);
                Assert(settings.ShowHighlighter);
                settings.ShowHighlighter = false;
                settings.IncreaseOpacityOnInteraction = true;
                settings.Save(path);
                toolbar.ApplySettings(OfficeTouchBar.Models.AppSettings.Load(path));
                Assert(((Button)toolbar.FindName("HighlighterToolButton")).Visibility == Visibility.Collapsed);
                var root = (FrameworkElement)toolbar.FindName("ContentRoot");
                toolbar.UpdateInteractionOpacity(true);
                toolbar.SetPointerTool(PointerTool.Pen);
                toolbar.ClosePalette();
                Assert(root.Opacity == settings.InteractionOpacity);
                toolbar.UpdateInteractionOpacity(false);
                Assert(root.Opacity == settings.OverlayOpacity);
            }
            finally { toolbar.Close(); System.IO.File.Delete(path); }
        });
        Check("clone result and legacy cleanup do not require switching this test desktop", () =>
        {
            var journal = System.IO.Path.GetTempFileName();
            try
            {
                var path = System.IO.Path.Combine(Environment.SystemDirectory, "DisplaySwitch.exe");
                var stale = new OfficeTouchBar.Infrastructure.DisplaySwitchService.OwnedProcess(Environment.ProcessId, 0, path, DateTime.UtcNow);
                System.IO.File.WriteAllText(journal, System.Text.Json.JsonSerializer.Serialize(new[] { stale }));
                using var service = new OfficeTouchBar.Infrastructure.DisplaySwitchService(journal);
                Assert(service.Cleanup(true).Contains("清理完毕") && System.IO.File.ReadAllText(journal) == "[]");
                service.ApplyClone = () => 5;
                Assert(service.SwitchToDuplicate().Contains("Windows 错误 5"));
                service.ApplyClone = () => 0;
                Assert(service.SwitchToDuplicate().Contains("已应用") && System.IO.File.ReadAllText(journal) == "[]");
            }
            finally { System.IO.File.Delete(journal); }
        });
        Check("retention dialog renders compact reference layout", () =>
        {
            var prompt = new InkRetentionWindow("test.pptx", "zh-CN", allowCancel: true);
            try
            {
                prompt.Show();
                prompt.UpdateLayout();
                var layout = (FrameworkElement)prompt.Content;
                var width = (int)Math.Ceiling(layout.ActualWidth);
                var height = (int)Math.Ceiling(layout.ActualHeight);
                Assert(width == 469 && height >= 210 && height <= 245);
                if (Environment.GetEnvironmentVariable("OTB_DIALOG_PREVIEW") is string file)
                {
                    var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
                    bitmap.Render(layout);
                    var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                    encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
                    using var output = System.IO.File.Create(file);
                    encoder.Save(output);
                }
            }
            finally { prompt.Close(); }
        });
        if (Environment.GetCommandLineArgs().Contains("--pointer"))
        {
            Check("Windows synthetic touch, pause, second stroke and ISF reload", () => PointerChecks.Run(false));
            Check("Windows synthetic pen, pause, second stroke and ISF reload", () => PointerChecks.Run(true));
        }
        Console.WriteLine($"{passed} Windows exit checks passed; {failed} failed.");
        return failed == 0 ? 0 : 1;
    }

    private sealed class ShutdownProbe : App
    {
        internal readonly string MutexName = $"OfficeTouchBar.Test.{Guid.NewGuid():N}";
        protected override void OnStartup(StartupEventArgs e)
        {
            // Exercise the real App.OnExit on a dispatcher with no desktop windows.
            Assert(TryAcquireInstance(MutexName));
            Shutdown();
        }
    }

    private static int CheckBackgroundShutdown()
    {
        var logs = System.IO.Directory.CreateTempSubdirectory("otb-shutdown-");
        try
        {
            OfficeTouchBar.Infrastructure.DiagnosticLog.UseTestDirectory(logs.FullName);
            var app = new ShutdownProbe { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.Run();
            using var leftover = Mutex.TryOpenExisting(app.MutexName, out var mutex) ? mutex : null;
            Assert(leftover is null);
            Assert(System.IO.File.ReadAllText(System.IO.Path.Combine(logs.FullName, "diagnostic.log")).Contains("application exiting"));
            Console.WriteLine("PASS dispatcher shutdown, final log flush and instance mutex release");
            return 0;
        }
        finally { logs.Delete(true); }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetWindowFeedbackSetting(nint hwnd, int type, uint flags, ref uint size, out int value);

    private static int CheckFeedback()
    {
        var sidebar = new OverlayWindow();
        var ink = new InkOverlayWindow();
        try
        {
            foreach (var handle in new[] { sidebar.Handle, ink.Handle })
                foreach (var type in new[] { 1, 7, 8, 9, 10 })
                {
                    uint size = sizeof(int);
                    Assert(GetWindowFeedbackSetting(handle, type, 0, ref size, out int enabled) && enabled == 0);
                }
            foreach (var key in new[] { "ExitButton", "NextButton", "PreviousButton", "PenButton" })
            {
                var button = (Button)sidebar.FindName(key);
                Assert(button.ToolTip == null && System.Windows.Automation.AutomationProperties.GetName(button).Length > 0);
            }
            Console.WriteLine("PASS native touch feedback disabled on both hidden HWNDs and sidebar labels have no popup");
            return 0;
        }
        finally { ink.Close(); sidebar.Close(); }
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static void Assert(bool value)
    {
        if (!value) throw new InvalidOperationException("Assertion failed");
    }
}
