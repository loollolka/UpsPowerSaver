using System.Globalization;

namespace UpsMode;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        // Числа и даты — по-русски (запятая в дробях), независимо от языка Windows.
        var ru = new CultureInfo("ru-RU");
        CultureInfo.DefaultThreadCurrentCulture = ru;
        CultureInfo.CurrentCulture = ru;

        if (args.Length > 0 && Cli.IsCommand(args[0])) return Cli.Run(args);

        // Служебный режим для проверки вёрстки: нарисовать окно в PNG, ничего не трогая.
        string? screenshot = null, fakeActive = null;
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "--screenshot") screenshot = args[i + 1];
            if (args[i] == "--fake-active") fakeActive = args[i + 1];
        }

        Mutex? single = null;
        if (screenshot == null)
        {
            single = new Mutex(true, @"Local\UpsMode.SingleInstance", out bool first);
            if (!first)
            {
                SingleInstance.SignalFirst();   // программа уже открыта — просто показать её окно
                return 0;
            }
        }

        var app = new App { ScreenshotPath = screenshot, FakeActive = fakeActive };
        app.InitializeComponent();
        int code = app.Run();
        GC.KeepAlive(single);
        return code;
    }
}

internal static class SingleInstance
{
    private const string EventName = @"Local\UpsMode.Activate";

    public static void SignalFirst()
    {
        try
        {
            using var ev = EventWaitHandle.OpenExisting(EventName);
            ev.Set();
        }
        catch { }
    }

    public static void Listen(Action onSignal)
    {
        var ev = new EventWaitHandle(false, EventResetMode.AutoReset, EventName);
        var thread = new Thread(() =>
        {
            while (true)
            {
                ev.WaitOne();
                onSignal();
            }
        })
        { IsBackground = true, Name = "single-instance" };
        thread.Start();
    }
}
