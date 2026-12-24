using System.Globalization;
using System.Reflection;
using System.Text;
using System.Windows.Threading;
using UpsMode.Native;

namespace UpsMode.Tests;

/// <summary>
/// dotnet run                       runs all tests
/// dotnet run -- --shots folder     makes the pictures for the README in folder\en and folder\ru
/// Windows are drawn far outside the visible screen and never take the focus.
/// </summary>
internal static class Runner
{
    /// <summary>The data folder of the current test: profiles.json, state.json, upsmode.json, upsmode.log.</summary>
    public static string Folder = "";

    private static readonly CultureInfo OwnCulture = CultureInfo.CurrentCulture;

    [STAThread]
    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        Engine.Pause = _ => { };
        Engine.GateName = @"Local\UpsMode.Tests";
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        new App().InitializeComponent();

        string root = Path.Combine(Path.GetTempPath(), "UpsMode.Tests." + Environment.ProcessId);
        try
        {
            if (args is ["--shots", var pictures])
            {
                Fresh(root, "shots");
                Pictures.Save(pictures);
                return 0;
            }

            int done = 0, failed = 0;
            foreach (var test in new[] { typeof(EngineTests), typeof(WindowTests) }.SelectMany(t => t.GetMethods(BindingFlags.Static | BindingFlags.Public)))
            {
                if (args.Length > 0 && !test.Name.Contains(args[0], StringComparison.OrdinalIgnoreCase)) continue;
                Fresh(root, test.Name);
                string name = test.Name.Replace("1_0", "1.0").Replace('_', ' ');
                done++;
                try
                {
                    test.Invoke(null, null);
                    Console.WriteLine("ok      " + name);
                }
                catch (TargetInvocationException e)
                {
                    failed++;
                    Console.WriteLine($"FAILED  {name}\n        {(e.InnerException is Wrong w ? w.Message : e.InnerException!.ToString()).Replace("\n", "\n        ")}");
                }
            }
            Console.WriteLine($"\n{done - failed} of {done} passed");
            return failed == 0 ? 0 : 1;
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    /// <summary>A new made-up PC and an empty data folder.</summary>
    public static void Fresh(string root, string name)
    {
        FakePc.Reset();
        CultureInfo.CurrentCulture = OwnCulture;
        Loc.OneRun = null;
        Loc.Set("en");
        Folder = Path.Combine(root, name);
        Directory.CreateDirectory(Folder);
    }

    public static string At(string file) => Path.Combine(Folder, file);

    public static string Resource(string name)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)!;
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }
}

internal sealed class Wrong(string message) : Exception(message);

internal static class Check
{
    public static void Equal<T>(T expected, T actual, string what)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new Wrong($"{what}\nexpected: {expected}\nactual:   {actual}");
    }

    public static void True(bool ok, string what)
    {
        if (!ok) throw new Wrong(what);
    }

    /// <summary>One of the lines contains this text.</summary>
    public static void Says(IEnumerable<string> lines, string text)
    {
        var all = lines.ToList();
        if (!all.Any(l => l.Contains(text))) throw new Wrong($"nobody says “{text}”:\n{string.Join("\n", all)}");
    }

    public static void Silent(IEnumerable<string> lines, string text)
    {
        if (lines.FirstOrDefault(l => l.Contains(text)) is { } line) throw new Wrong($"“{text}” should not be here: {line}");
    }
}
