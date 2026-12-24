using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using UpsMode.Native;

namespace UpsMode;

public partial class MainWindow : Window
{
    private readonly Engine _engine;
    private readonly CpuSensors _cpu = new();
    private readonly DispatcherTimer _timer;
    private GpuInfo? _gpu;
    private IReadOnlyDictionary<string, Brightness>? _brightness;
    private bool _brightnessAsked;
    private double? _lastTotal;
    private bool _busy;
    private bool _logHasText;

    internal MainWindow(Engine engine)
    {
        InitializeComponent();
        _engine = engine;
        _engine.Logged += text => Dispatcher.BeginInvoke(() => AppendLog(text));

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _timer.Tick += (_, _) =>
        {
            UpdateMeters();
            // A shortcut with --apply or --restore may have worked meanwhile: the button must not be the wrong one.
            if (!_busy && !_engine.DryRun && _engine.RefreshState()) Render();
        };
        _timer.Start();

        // The person may have edited profiles.json in Notepad: read it again when the window is active again.
        Activated += (_, _) => { if (!_engine.DryRun) Reload(); };
        Closed += (_, _) =>
        {
            _timer.Stop();
            _cpu.Dispose();
        };

        if (!_engine.DryRun)
        {
            MaxHeight = SystemParameters.WorkArea.Height;
            SourceInitialized += (_, _) => FitScreen();
            LocationChanged += (_, _) => FitScreen();
            DpiChanged += (_, _) => FitScreen();
            SizeChanged += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => Screens.KeepInside(new WindowInteropHelper(this).Handle));
        }

        UpdateMeters();
        Render();
        ShowLog(false);
    }

    /// <summary>
    /// The window is never higher than the work area of the monitor it is on (1080 lines at 150 % scaling leave
    /// about 670 of its units): what does not fit is scrolled.
    /// </summary>
    private void FitScreen()
    {
        if (Screens.WorkHeight(new WindowInteropHelper(this).Handle) is int pixels)
            MaxHeight = pixels / VisualTreeHelper.GetDpi(this).DpiScaleY;
    }

    private Profile CurrentProfile =>
        _engine.Config.Profiles.FirstOrDefault(p => p.Id == _engine.State?.ProfileId) ?? _engine.Config.Profiles[0];

    /// <summary>Reads settings and state from the disk again.</summary>
    internal void Reload()
    {
        if (_busy) return;
        _engine.LoadConfig();
        _engine.RefreshState();
        Render();
    }

    private void Render()
    {
        var p = CurrentProfile;
        bool active = _engine.State != null;
        bool canHibernate = PowerPlan.CanHibernate;

        ProfileTitle.Text = p.Title;
        ProfileHint.Text = p.TitleHint;

        ProfileLines.Children.Clear();
        foreach (var line in _engine.Describe(p, new PcFacts(_gpu, canHibernate, Displays.Enumerate(), _brightness)))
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
        AskBrightness(p);

        ApplyBtn.Visibility = active ? Visibility.Collapsed : Visibility.Visible;
        RestoreBtn.Visibility = active ? Visibility.Visible : Visibility.Collapsed;

        if (_busy)
        {
            StatusDot.Fill = Brush("Accent");
            StatusText.Text = Loc.T("Применяю настройки…", "Applying the settings…");
        }
        else if (active)
        {
            string since = Loc.When(_engine.State!.AppliedAt);
            StatusDot.Fill = Brush("Accent");
            StatusText.Text = Loc.T($"Экономия включена с {since}. Когда дадут свет, нажмите «Вернуть как было».",
                $"Power saving is on since {since}. When the power is back, press “Restore everything”.");
        }
        else
        {
            StatusDot.Fill = Brush("Good");
            StatusText.Text = Loc.T("Обычный режим", "Normal mode");
        }

        PowerOffHint.Text = canHibernate
            ? Loc.T("Гибернация сохранит всё открытое: включите ПК, когда дадут свет, и всё будет на месте. Из онлайн-игр всё равно выкинет.",
                "Hibernation saves everything that is open: turn the PC on when the power is back and it is all there. Online games will still drop you.")
            : Loc.T("Гибернация в Windows выключена, поэтому сохраните работу сами. Включить её: командная строка от администратора, powercfg /hibernate on",
                "Hibernation is off in Windows, so save your work yourself. To turn it on: command prompt as administrator, powercfg /hibernate on");

        ApplyBtn.IsEnabled = RestoreBtn.IsEnabled = ShutdownBtn.IsEnabled = EnBtn.IsEnabled = RuBtn.IsEnabled = !_busy;
        HibernateBtn.IsEnabled = !_busy && canHibernate;
        MarkLanguage(EnBtn, Loc.En);
        MarkLanguage(RuBtn, !Loc.En);

        string?[] errors = [_engine.ConfigError, _engine.StateError];
        ConfigWarnText.Text = string.Join(Environment.NewLine, errors.Where(e => e != null));
        ConfigWarn.Visibility = ConfigWarnText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static void MarkLanguage(Button button, bool chosen)
    {
        button.Background = chosen ? Brush("Raised") : Brushes.Transparent;
        button.BorderBrush = chosen ? Brush("Line") : Brushes.Transparent;
        button.Foreground = Brush(chosen ? "Ink" : "Muted");
    }

    /// <summary>
    /// If the profile changes the brightness, asks the monitors once whether they take such commands. That takes up to
    /// a few seconds, so it goes on in the background.
    /// </summary>
    private async void AskBrightness(Profile p)
    {
        if (_brightnessAsked || p.PrimaryBrightness == null && p.SecondaryBrightness == null) return;
        _brightnessAsked = true;
        _brightness = await Task.Run(Displays.ReadBrightness);
        Render();
    }

    private void UpdateMeters()
    {
        var (cpuW, load) = _cpu.Read();
        _gpu = Nvml.Read();
        double? gpuW = _gpu != null && !double.IsNaN(_gpu.PowerW) ? _gpu.PowerW : null;

        CpuValue.Text = cpuW is double c ? Watts(c) : "—";
        CpuSub.Text = load is double l ? Loc.T($"загрузка {l:0} %", $"load {l:0}%") : _cpu.HasPower ? "" : Loc.T("нет датчика", "no sensor");

        GpuValue.Text = gpuW is double g ? Watts(g) : "—";
        GpuSub.Text = _gpu == null ? Loc.T("карты NVIDIA нет", "no NVIDIA card")
            : !double.IsNaN(_gpu.LimitW) ? Loc.T($"лимит {_gpu.LimitW:0} Вт", $"limit {_gpu.LimitW:0} W") : "";

        if (cpuW + gpuW is double total) _lastTotal = total;
        TotalValue.Text = cpuW + gpuW is double sum ? Watts(sum) : "—";
        TotalSub.Text = _engine.State?.BaselineW is double baseline
            ? Loc.T($"было {baseline:0} Вт", $"was {baseline:0} W")
            : Loc.T("проц. + видео", "CPU + GPU");
    }

    private static string Watts(double value) => Loc.T($"{value:0} Вт", $"{value:0} W");

    // ------------------------------------------------------------------ buttons

    private async void OnApply(object sender, RoutedEventArgs e) => await TurnOn();

    private async void OnRestore(object sender, RoutedEventArgs e) => await RunBusy(_engine.Restore);

    internal Task TurnOn()
    {
        var p = CurrentProfile;
        double? baseline = _lastTotal;
        return RunBusy(() => _engine.Apply(p, baseline));
    }

    internal async Task RunBusy(Action action)
    {
        _busy = true;
        Render();
        ShowLog(true);
        try { await Task.Run(action); }
        catch (Exception ex) { AppendLog(Loc.T("Ошибка: ", "Error: ") + ex.Message); }
        finally
        {
            _busy = false;
            UpdateMeters();
            Render();
        }
    }

    private void OnEnglish(object sender, RoutedEventArgs e) => SwitchLanguage("en");

    private void OnRussian(object sender, RoutedEventArgs e) => SwitchLanguage("ru");

    /// <summary>Texts from the XAML change by themselves, the rest is written again here.</summary>
    internal void SwitchLanguage(string code)
    {
        _engine.SetLanguage(code);
        UpdateMeters();
        Render();
        ShowLog(LogBox.Visibility == Visibility.Visible);
    }

    private void OnHibernate(object sender, RoutedEventArgs e)
    {
        if (Confirmed(Loc.T(
                "Уйти в гибернацию?\n\nВсё открытое сохранится на диск, ПК выключится. Когда дадут свет, просто включите его.",
                "Hibernate now?\n\nEverything that is open is saved to the disk and the PC turns off. When the power is back, just turn it on.")))
            TurnOff(PcPower.Hibernate);
    }

    private void OnShutdown(object sender, RoutedEventArgs e)
    {
        if (Confirmed(Loc.T(
                "Выключить ПК?\n\nПрограммы закроются. Если где-то есть несохранённое, Windows спросит, что с ним делать.",
                "Shut down the PC?\n\nThe programs will close. If something is not saved, Windows will ask what to do with it.")))
            TurnOff(PcPower.ShutDown);
    }

    private bool Confirmed(string question) =>
        MessageBox.Show(this, question, Loc.AppName, MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK;

    private void TurnOff(Action action)
    {
        if (_engine.DryRun) return;
        try { action(); }
        catch (Exception ex) { Warn(Loc.T("Не получилось: ", "It did not work: ") + ex.Message); }
    }

    private void OnSettings(object sender, RoutedEventArgs e)
    {
        // The one that belongs to Windows, not a file with this name next to the program
        string notepad = Path.Combine(Environment.SystemDirectory, "notepad.exe");
        try { Procs.Start(File.Exists(notepad) ? notepad : "notepad.exe", $"\"{_engine.ProfilesPath}\""); }
        catch (Exception ex) { Warn(Loc.T("Не удалось открыть настройки: ", "The settings could not be opened: ") + ex.Message); }
    }

    private void Warn(string text) => MessageBox.Show(this, text, Loc.AppName, MessageBoxButton.OK, MessageBoxImage.Warning);

    private void OnToggleLog(object sender, RoutedEventArgs e)
    {
        ShowLog(LogBox.Visibility != Visibility.Visible);
        // On a small screen the log opens below the edge
        if (LogBox.IsVisible) Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => LogBox.BringIntoView());
    }

    // ------------------------------------------------------------------ log

    private void ShowLog(bool show)
    {
        LogBox.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        LogToggle.Content = show ? Loc.T("Скрыть журнал", "Hide log") : Loc.T("Показать журнал", "Show log");
        if (!_logHasText) LogText.Text = Loc.T("Пока ничего не делалось.", "Nothing has been done yet.");
    }

    private void AppendLog(string text)
    {
        LogText.Text = _logHasText ? LogText.Text + Environment.NewLine + text : text;
        _logHasText = true;
        LogScroll.ScrollToEnd();
    }

    private static Brush Brush(string key) => (Brush)Application.Current.Resources[key];
}
