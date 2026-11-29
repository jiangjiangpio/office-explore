using System.Windows;
using OfficeTouchBar.Infrastructure;

namespace OfficeTouchBar;

public partial class App : System.Windows.Application
{
    private Mutex? _singleInstanceMutex;
    private MainController? _controller;
    private bool _ownsSingleInstanceMutex;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        try
        {
            if (!TryAcquireInstance("OfficeTouchBar.SingleInstance"))
            {
                if (!e.Args.Contains("--startup", StringComparer.OrdinalIgnoreCase)) System.Windows.MessageBox.Show(
                    "OfficeTouchBar 已在后台运行。\n\n请查看系统托盘区域的图标，或双击托盘图标打开设置窗口。",
                    "OfficeTouchBar",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                Shutdown();
                return;
            }
            _controller = new MainController();
            _controller.Start(e.Args.Contains("--startup", StringComparer.OrdinalIgnoreCase));
            DiagnosticLog.Write($"application started version={typeof(App).Assembly.GetName().Version} path={Environment.ProcessPath}");
            SessionEnding += (_, _) => Shutdown();
        }
        catch (Exception ex)
        {
            DiagnosticLog.Write($"startup failed: {ex}");
            System.Windows.MessageBox.Show(
                $"OfficeTouchBar 启动失败：\n{ex.Message}\n\n详细信息已写入 %APPDATA%\\OfficeTouchBar\\diagnostic.log。",
                "OfficeTouchBar",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown();
        }
    }

    internal bool TryAcquireInstance(string name)
    {
        _singleInstanceMutex = new Mutex(false, name);
        try { _ownsSingleInstanceMutex = _singleInstanceMutex.WaitOne(0); }
        catch (AbandonedMutexException) { _ownsSingleInstanceMutex = true; }
        if (!_ownsSingleInstanceMutex)
        {
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
        }
        return _ownsSingleInstanceMutex;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            _controller?.Dispose();
            DiagnosticLog.Write("application exiting");
            DiagnosticLog.FlushAsync().GetAwaiter().GetResult();
        }
        finally
        {
            if (_ownsSingleInstanceMutex)
            {
                _singleInstanceMutex!.ReleaseMutex();
                _ownsSingleInstanceMutex = false;
            }
            _singleInstanceMutex?.Dispose();
            base.OnExit(e);
        }
    }
}
