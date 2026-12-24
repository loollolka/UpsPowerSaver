// A made-up PC. The classes here have the same names and methods as the ones in ..\Native, but there is no call to
// Windows behind them: no monitors, power plans, programs, registry, administrator prompts or shutdown.

namespace UpsMode.Native;

internal static class FakePc
{
    public sealed class FakeMonitor : DisplayInfo
    {
        public bool On = true, Plugged = true;
        public int[] Rates = [];
        /// <summary>null: does not answer over DDC/CI.</summary>
        public Brightness? Light;
        /// <summary>The driver says "done" but the monitor stays off, only "Extend" helps.</summary>
        public bool StaysOff;
        /// <summary>Set to 60 Hz it reports 59, like many real ones (59.94).</summary>
        public bool Says59;
        public bool? Pending;
    }

    public sealed class FakePlan
    {
        public string Name = "";
        public Dictionary<Guid, uint> Values = [];
    }

    public sealed record FakeProgram(int Pid, int Parent, string Exe, string CommandLine)
    {
        public string Name => Path.GetFileNameWithoutExtension(Exe);
    }

    public static List<FakeMonitor> Monitors = [];
    public static GpuInfo? Gpu;
    public static double? CpuW;
    public static Dictionary<Guid, FakePlan> Plans = [];
    public static Guid ActivePlan, PowerMode;
    public static bool HibernateOn;
    public static List<FakeProgram> Programs = [];
    public static bool SteamGame;
    public static bool OpensAtSignIn;

    /// <summary>The program was started as administrator.</summary>
    public static bool Admin;
    /// <summary>The person presses No in the administrator prompt.</summary>
    public static bool SaysNo;
    public static int Prompts;

    /// <summary>Height of the work area in real pixels.</summary>
    public static int WorkHeight;

    /// <summary>Every change of the PC, in order. Before each of them the test may look around.</summary>
    public static List<string> Changes = [];
    public static Action<string>? BeforeChange;
    /// <summary>Called when the active power plan is read: the first thing the program does to remember how it was.</summary>
    public static Action? WhenRemembering;

    public static readonly Guid HighPerformance = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
    public static readonly Guid BestPerformance = new("ded574b5-45a0-4f42-8737-46345c09c238");

    /// <summary>A usual desktop PC: two monitors, an NVIDIA card, hibernation is on.</summary>
    public static void Reset()
    {
        Monitors =
        [
            new() { Device = @"\\.\DISPLAY1", MonitorId = @"AAA0001\1", Name = "Studio 27", Primary = true, Width = 2560, Height = 1440, Bpp = 32,
                Hz = 165, Rates = [59, 60, 120, 144, 165], Light = new(70, 100), Says59 = true },
            new() { Device = @"\\.\DISPLAY2", MonitorId = @"BBB0002\2", Name = "Office 24", X = 2560, Y = 200, Width = 1920, Height = 1080, Bpp = 32,
                Hz = 75, Rates = [60, 75], Light = new(40, 50) }
        ];
        Gpu = new("NVIDIA GeForce RTX", 38, 6, 200, 200, 100, 220);
        CpuW = 41;
        Plans = new()
        {
            [PowerPlan.Balanced] = new() { Name = "Balanced", Values = { [PowerPlan.BoostMode] = 2, [PowerPlan.ProcMax] = 100, [PowerPlan.Epp] = 33, [PowerPlan.VideoIdle] = 600 } },
            [HighPerformance] = new() { Name = "High performance", Values = { [PowerPlan.BoostMode] = 2, [PowerPlan.ProcMax] = 100, [PowerPlan.Epp] = 0, [PowerPlan.VideoIdle] = 900 } }
        };
        ActivePlan = HighPerformance;
        PowerMode = BestPerformance;
        HibernateOn = true;
        Programs = [];
        SteamGame = OpensAtSignIn = Admin = SaysNo = false;
        Prompts = 0;
        WorkHeight = 2000;
        Changes = [];
        BeforeChange = null;
        WhenRemembering = null;
    }

    public static void Change(string what)
    {
        BeforeChange?.Invoke(what);
        lock (Changes) Changes.Add(what);
    }

    /// <summary>The whole PC in one text: two equal texts mean that everything is as it was.</summary>
    public static string Everything() => string.Join("\n",
    [
        .. Monitors.Select(m => $"{m.Name}: on {m.On}, {m.Width}x{m.Height} at {m.X},{m.Y}, {m.Hz} Hz, brightness {m.Light?.Current}"),
        $"card limit {Gpu?.LimitW}",
        $"plan {Plans[ActivePlan].Name}, mode {PowerMode}, plans {string.Join(", ", Plans.Values.Select(p => p.Name))}",
        $"programs {string.Join(", ", Programs.Select(p => p.CommandLine))}",
        $"opens at sign-in {OpensAtSignIn}"
    ]);

    public static FakeMonitor Main => Monitors[0];
    public static FakeMonitor Second => Monitors[1];
    public static FakeMonitor? At(string device) => Monitors.FirstOrDefault(m => m.Device == device);
}

internal static partial class Displays
{
    public static List<DisplayInfo> Enumerate() => FakePc.Monitors.Where(m => m is { On: true, Plugged: true })
        .Select(m => new DisplayInfo
        {
            Device = m.Device, MonitorId = m.MonitorId, Name = m.Name, Primary = m.Primary, X = m.X, Y = m.Y,
            Width = m.Width, Height = m.Height, Hz = m.Hz, Bpp = m.Bpp
        }).ToList();

    public static List<int> RefreshRates(string device, int width, int height, int bpp) => [.. FakePc.At(device)?.Rates ?? []];

    public static int SetRefresh(string device, int hz, bool testOnly)
    {
        if (FakePc.At(device) is not { On: true } m) return -5;
        if (!m.Rates.Contains(hz)) return -2;
        if (testOnly) return 0;
        FakePc.Change($"{m.Name}: {hz} Hz");
        m.Hz = hz == 60 && m.Says59 ? 59 : hz;
        return 0;
    }

    public static int Detach(string device)
    {
        FakePc.At(device)!.Pending = false;
        return 0;
    }

    public static int Attach(DisplayInfo d)
    {
        if (FakePc.At(d.Device) is not { Plugged: true } m) return -2;
        m.Pending = true;
        (m.X, m.Y, m.Hz) = (d.X, d.Y, d.Hz);
        return 0;
    }

    public static int Commit()
    {
        foreach (var m in FakePc.Monitors.Where(m => m.Pending != null))
        {
            FakePc.Change($"{m.Name}: {(m.Pending == true ? "on" : "off")}");
            m.On = m.Pending == true && !m.StaysOff;
            m.Pending = null;
        }
        return 0;
    }

    public static int ExtendAll()
    {
        FakePc.Change("extend");
        foreach (var m in FakePc.Monitors.Where(m => m.Plugged)) m.On = true;
        return 0;
    }

    public static Dictionary<string, Brightness> ReadBrightness() =>
        FakePc.Monitors.Where(m => m is { On: true, Plugged: true, Light: not null }).ToDictionary(m => m.Device, m => m.Light!.Value);

    public static bool SetBrightness(string device, int percent)
    {
        if (FakePc.At(device) is not { On: true, Light: { } light } m) return false;
        FakePc.Change($"{m.Name}: brightness {percent}%");
        m.Light = light with { Current = (int)Math.Round(percent * light.Max / 100.0) };
        return true;
    }
}

internal static partial class Nvml
{
    public static GpuInfo? Read() => FakePc.Gpu is { } g && FakePc.ActivePlan == PowerPlan.Ours ? g with { PowerW = g.PowerW - 16 } : FakePc.Gpu;

    public static int SetLimit(double watts)
    {
        if (FakePc.Gpu == null) return Unavailable;
        if (!FakePc.Admin) return NoPermission;
        FakePc.Change($"card limit {watts:0.###} W");
        FakePc.Gpu = FakePc.Gpu with { LimitW = watts };
        return 0;
    }
}

internal static partial class AdminHelper
{
    public static bool AlreadyAdmin => FakePc.Admin;

    public static void SetGpuLimit(double watts)
    {
        FakePc.Prompts++;
        if (FakePc.SaysNo) throw new InvalidOperationException("you declined the administrator prompt");

        // The copy with administrator rights: it gets the same command line and runs the same code as the real one
        FakePc.Admin = true;
        try
        {
            int code = Cli.Run(Arguments(watts));
            if (code != 0) throw new InvalidOperationException("the driver returned error " + code);
        }
        finally { FakePc.Admin = false; }
    }
}

internal static partial class PowerPlan
{
    public static bool CanHibernate => FakePc.HibernateOn;

    public static Guid GetActive()
    {
        var hook = FakePc.WhenRemembering;
        FakePc.WhenRemembering = null;
        hook?.Invoke();
        return FakePc.ActivePlan;
    }

    public static List<Guid> All() => [.. FakePc.Plans.Keys];
    public static bool Exists(Guid scheme) => FakePc.Plans.ContainsKey(scheme);
    public static string Name(Guid scheme) => FakePc.Plans[scheme].Name;
    public static uint? ReadAc(Guid scheme, Guid sub, Guid setting) => FakePc.Plans[scheme].Values.TryGetValue(setting, out uint v) ? v : null;

    public static void EnsureOurs(string name, string description)
    {
        FakePc.Change("own plan");
        if (!Exists(Ours)) FakePc.Plans[Ours] = new() { Values = new(FakePc.Plans[Balanced].Values) };
        FakePc.Plans[Ours].Name = name;
    }

    public static void Write(Guid sub, Guid setting, uint value) => FakePc.Plans[Ours].Values[setting] = value;
    public static void TryWrite(Guid sub, Guid setting, uint value) => Write(sub, setting, value);
    public static void CopyFromBalanced(Guid sub, Guid setting)
    {
        if (ReadAc(Balanced, sub, setting) is uint v) Write(sub, setting, v);
    }

    public static void SetActive(Guid scheme)
    {
        if (!Exists(scheme)) throw new InvalidOperationException("no such plan");
        FakePc.Change($"plan {Name(scheme)}");
        FakePc.ActivePlan = scheme;
    }

    public static void Delete(Guid scheme)
    {
        if (scheme == FakePc.ActivePlan) throw new InvalidOperationException("the active plan cannot be deleted");
        FakePc.Change($"plan {Name(scheme)} deleted");
        FakePc.Plans.Remove(scheme);
    }

    public static Guid GetOverlay() => FakePc.PowerMode;

    public static void SetOverlay(Guid overlay)
    {
        FakePc.Change("power mode");
        FakePc.PowerMode = overlay;
    }
}

internal static partial class Procs
{
    public const int CurrentSession = 1;

    public static List<ProcRow> Snapshot() => FakePc.Programs.Select(p => new ProcRow(p.Pid, p.Parent, p.Name, CurrentSession, 0)).ToList();
    public static string? GetPath(int pid) => FakePc.Programs.Find(p => p.Pid == pid)?.Exe;
    public static string? GetCommandLine(int pid) => FakePc.Programs.Find(p => p.Pid == pid)?.CommandLine;
    public static bool SteamGameRunning() => FakePc.SteamGame;
    public static bool WaitGone(IEnumerable<string> names, int timeoutMs) => !FakePc.Programs.Any(p => names.Contains(p.Name));

    public static bool Kill(int pid)
    {
        FakePc.Change($"end {FakePc.Programs.Find(p => p.Pid == pid)?.Name}");
        return FakePc.Programs.RemoveAll(p => p.Pid == pid || p.Parent == pid) > 0;
    }

    /// <summary>Starts a made-up program, or gives a running one a command. "-shutdown" is the polite exit of Steam.</summary>
    public static void Start(string exe, string args)
    {
        string name = Path.GetFileNameWithoutExtension(exe);
        FakePc.Change($"start {name} {args}".TrimEnd());
        if (args == "-shutdown") FakePc.Programs.RemoveAll(p => p.Name == name);
        else if (!FakePc.Programs.Any(p => p.Name == name))
            FakePc.Programs.Add(new(FakePc.Programs.Count + 100, 1, exe, $"\"{exe}\" {args}".TrimEnd()));
    }
}

internal static class Autostart
{
    public static void Set(bool on)
    {
        FakePc.Change($"opens at sign-in: {on}");
        FakePc.OpensAtSignIn = on;
    }
}

internal static class PcPower
{
    public static void Hibernate() => FakePc.Change("hibernate");
    public static void ShutDown() => FakePc.Change("shut down");
}

internal sealed class CpuSensors : IDisposable
{
    public bool HasPower => FakePc.CpuW != null;
    public (double? PowerW, double? LoadPercent) Read() => (FakePc.ActivePlan == PowerPlan.Ours ? FakePc.CpuW - 17 : FakePc.CpuW, 7);
    public void Dispose() { }
}

internal static class Screens
{
    public static int? WorkHeight(IntPtr window) => FakePc.WorkHeight;
    public static void KeepInside(IntPtr window) { }
}

internal static class ConsoleOutput
{
    public static TextWriter Open() => Console.Out;
}
