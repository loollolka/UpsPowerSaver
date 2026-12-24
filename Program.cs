using System.Runtime.InteropServices;

// nvml.dll and all other libraries are taken only from the Windows folder, never from the folder of the program:
// it can be started with administrator rights, and a planted file must not get them.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace UpsMode;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        const string lang = "--lang=";
        Loc.OneRun = args.LastOrDefault(a => a.StartsWith(lang, StringComparison.OrdinalIgnoreCase))?[lang.Length..].ToLowerInvariant() switch
        {
            "ru" => "ru",
            "en" => "en",
            _ => null
        };
        args = args.Where(a => !a.StartsWith(lang, StringComparison.OrdinalIgnoreCase)).ToArray();

        if (args.Length > 0 && Cli.IsCommand(args[0])) return Cli.Run(args);

        // To check the layout: draw the window to a PNG and touch nothing.
        string? screenshot = null, fakeActive = null;
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "--screenshot") screenshot = args[i + 1];
            if (args[i] == "--fake-active") fakeActive = args[i + 1];
        }

        Mutex? single = null;
        if (screenshot == null)
        {
            single = new Mutex(true, SingleInstance.MutexName, out bool first);
            if (!first)
            {
                SingleInstance.SignalFirst();   // the program is already open, just show its window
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
