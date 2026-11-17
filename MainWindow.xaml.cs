using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using UpsMode.Native;

namespace UpsMode;

public partial class MainWindow : Window
{
    private readonly Engine _engine;
    private readonly CpuSensors _cpu = new();
    private readonly DispatcherTimer _timer;
    private double? _lastTotal;
    private bool _busy;
    private bool _logHasText;

    internal MainWindow(Engine engine)
    {
        InitializeComponent();
        _engine = engine;
        _engine.Logged += text => Dispatcher.BeginInvoke(() => AppendLog(text));

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _timer.Tick += (_, _) => UpdateMeters();
        _timer.Start();

        // Пользователь мог поправить profiles.json в Блокноте — перечитываем, когда окно снова активно.
        Activated += (_, _) =>
        {
            if (_busy || _engine.DryRun) return;
            _engine.LoadConfig();
            Render();
        };
        Closed += (_, _) =>
        {
            _timer.Stop();
            _cpu.Dispose();
        };

        Render();
        UpdateMeters();
    }

    private Profile CurrentProfile =>
        _engine.Config.Profiles.FirstOrDefault(p => p.Id == _engine.State?.ProfileId) ?? _engine.Config.Profiles[0];

    private void Render()
    {
        var p = CurrentProfile;
        bool active = _engine.State != null;

        ProfileTitle.Text = p.Name;
        ProfileHint.Text = p.Hint;

        ProfileLines.Children.Clear();
        foreach (var line in Engine.Describe(p))
        {
            var row = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
            row.ColumnDefinitions.Add(new ColumnDefinition());

            var label = new TextBlock { Text = line.Label, Foreground = Brush("Muted") };
            var value = new TextBlock { Text = line.Value, Foreground = Brush("Ink"), TextWrapping = TextWrapping.Wrap };
            Grid.SetColumn(value, 1);
            row.Children.Add(label);
            row.Children.Add(value);
            ProfileLines.Children.Add(row);
        }

        ApplyBtn.Visibility = active ? Visibility.Collapsed : Visibility.Visible;
        RestoreBtn.Visibility = active ? Visibility.Visible : Visibility.Collapsed;

        if (_busy)
        {
            StatusDot.Fill = Brush("Accent");
            StatusText.Text = "Применяю настройки…";
        }
        else if (active)
        {
            StatusDot.Fill = Brush("Accent");
            StatusText.Text = $"Экономия включена с {_engine.State!.AppliedAt:HH:mm}. Дадут свет — нажмите «Вернуть как было».";
        }
        else
        {
            StatusDot.Fill = Brush("Good");
            StatusText.Text = "Обычный режим";
        }

        ApplyBtn.IsEnabled = RestoreBtn.IsEnabled = HibernateBtn.IsEnabled = ShutdownBtn.IsEnabled = !_busy;

        ConfigWarn.Visibility = _engine.ConfigError != null ? Visibility.Visible : Visibility.Collapsed;
        ConfigWarnText.Text = _engine.ConfigError ?? "";
    }

    private void UpdateMeters()
    {
        var (cpuW, load) = _cpu.Read();
        var gpu = Nvml.Read();
        double? gpuW = gpu != null && !double.IsNaN(gpu.PowerW) ? gpu.PowerW : null;

        CpuValue.Text = cpuW is double c ? $"{c:0} Вт" : "—";
        CpuSub.Text = load is double l ? $"загрузка {l:0} %" : _cpu.HasPower ? "" : "нет датчика";

        GpuValue.Text = gpuW is double g ? $"{g:0} Вт" : "—";
        GpuSub.Text = gpu == null ? "нет NVIDIA" : !double.IsNaN(gpu.LimitW) ? $"лимит {gpu.LimitW:0} Вт" : "";

        if (cpuW is double cw && gpuW is double gw)
        {
            _lastTotal = cw + gw;
            TotalValue.Text = $"{_lastTotal:0} Вт";
        }
        else TotalValue.Text = "—";

        TotalSub.Text = _engine.State?.BaselineW is double baseline ? $"было {baseline:0} Вт" : "проц. + видео";
    }

    // ------------------------------------------------------------------ кнопки

    private async void OnApply(object sender, RoutedEventArgs e)
    {
        var p = CurrentProfile;
        double? baseline = _lastTotal;
        await RunBusy(() => _engine.Apply(p, baseline));
    }

    private async void OnRestore(object sender, RoutedEventArgs e) => await RunBusy(_engine.Restore);

    private async Task RunBusy(Action action)
    {
        _busy = true;
        Render();
        ShowLog(true);
        try { await Task.Run(action); }
        catch (Exception ex) { AppendLog("Ошибка: " + ex.Message); }
        finally
        {
            _busy = false;
            Render();
            UpdateMeters();
        }
    }

    private void OnHibernate(object sender, RoutedEventArgs e)
    {
        if (!PowerPlan.CanHibernate)
        {
            MessageBox.Show(this, "Гибернация в Windows выключена. Можно выключить ПК обычным способом.",
                "Режим ИБП", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (MessageBox.Show(this,
                "Уйти в гибернацию?\n\nВсё открытое сохранится на диск, ПК выключится. " +
                "Когда дадут свет — просто включите его.",
                "Режим ИБП", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;

        RunShutdown("/h");
    }

    private void OnShutdown(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this,
                "Выключить ПК?\n\nПрограммы закроются. Если где-то есть несохранённое, Windows спросит, что с ним делать.",
                "Режим ИБП", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;

        RunShutdown("/s /t 0");
    }

    private void RunShutdown(string args)
    {
        if (_engine.DryRun) return;
        try
        {
            using var _ = Process.Start(new ProcessStartInfo("shutdown.exe", args) { UseShellExecute = false, CreateNoWindow = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Не получилось: " + ex.Message, "Режим ИБП", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnSettings(object sender, RoutedEventArgs e)
    {
        try
        {
            using var _ = Process.Start(new ProcessStartInfo("notepad.exe", $"\"{_engine.ProfilesPath}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Не удалось открыть настройки: " + ex.Message, "Режим ИБП", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnToggleLog(object sender, RoutedEventArgs e) => ShowLog(LogBox.Visibility != Visibility.Visible);

    // ------------------------------------------------------------------ журнал

    private void ShowLog(bool show)
    {
        LogBox.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        LogToggle.Content = show ? "Скрыть журнал" : "Показать журнал";
    }

    private void AppendLog(string text)
    {
        LogText.Text = _logHasText ? LogText.Text + Environment.NewLine + text : text;
        _logHasText = true;
        LogScroll.ScrollToEnd();
    }

    private static Brush Brush(string key) => (Brush)Application.Current.Resources[key];
}
