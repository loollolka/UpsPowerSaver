using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace UpsMode;

public partial class App : Application
{
    internal string? ScreenshotPath { get; init; }
    internal string? FakeActive { get; init; }

    private Engine? _engine;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnCrash;

        bool passive = ScreenshotPath != null;
        _engine = Engine.Open(dryRun: passive);
        if (passive && FakeActive != null) _engine.FakeActive(FakeActive);

        var window = new MainWindow(_engine);
        MainWindow = window;

        if (passive)
        {
            TakeScreenshot(window, ScreenshotPath!);
            return;
        }

        window.Show();
        SingleInstance.Listen(() => Dispatcher.BeginInvoke(() =>
        {
            if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
            window.Activate();
            window.Topmost = true;
            window.Topmost = false;
        }));
    }

    /// <summary>Draws the window to a PNG outside the visible screen, to check the layout without showing the window.</summary>
    private async void TakeScreenshot(MainWindow window, string path)
    {
        try
        {
            ShowOutsideTheScreen(window);
            await Task.Delay(5200);   // let the sensors update a couple of times
            Save((FrameworkElement)window.Content, path, 1);
            Shutdown(0);
        }
        catch (Exception ex)
        {
            try { File.WriteAllText(path + ".error.txt", ex.ToString()); } catch { }
            Shutdown(1);
        }
    }

    internal static void ShowOutsideTheScreen(Window window)
    {
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = -30000;
        window.Top = -30000;
        window.ShowInTaskbar = false;
        window.ShowActivated = false;
        window.Show();
    }

    /// <param name="scale">2: twice as many pixels, for sharp pictures in the README.</param>
    internal static void Save(FrameworkElement root, string path, int scale)
    {
        var bitmap = new RenderTargetBitmap(
            (int)Math.Ceiling(root.ActualWidth * scale), (int)Math.Ceiling(root.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bitmap.Render(root);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        encoder.Save(file);
    }

    private void OnCrash(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        try
        {
            if (_engine != null && !_engine.DryRun)
                File.AppendAllText(_engine.LogPath, $"{DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)}  CRASH: {e.Exception}{Environment.NewLine}");
        }
        catch { }
        MessageBox.Show(Loc.T("Что-то пошло не так:\n\n", "Something went wrong:\n\n") + e.Exception.Message, Loc.AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}
