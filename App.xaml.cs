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
        _engine = new Engine(dryRun: passive);
        _engine.Load();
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

    /// <summary>Рисует окно в PNG за пределами экрана — чтобы проверить вёрстку, не показывая окно.</summary>
    private async void TakeScreenshot(MainWindow window, string path)
    {
        try
        {
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = -30000;
            window.Top = -30000;
            window.ShowInTaskbar = false;
            window.ShowActivated = false;
            window.Show();
            await Task.Delay(5200);   // дать датчикам пару раз обновиться

            var root = (FrameworkElement)window.Content;
            var bitmap = new RenderTargetBitmap(
                (int)Math.Ceiling(root.ActualWidth), (int)Math.Ceiling(root.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(root);

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var file = File.Create(path)) encoder.Save(file);
            Shutdown(0);
        }
        catch (Exception ex)
        {
            try { File.WriteAllText(path + ".error.txt", ex.ToString()); } catch { }
            Shutdown(1);
        }
    }

    private void OnCrash(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        try
        {
            if (_engine != null && !_engine.DryRun)
                File.AppendAllText(_engine.LogPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  СБОЙ: {e.Exception}{Environment.NewLine}");
        }
        catch { }
        MessageBox.Show("Что-то пошло не так:\n\n" + e.Exception.Message, "Режим ИБП", MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}
