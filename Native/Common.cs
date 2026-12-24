using System.Globalization;
using System.Text.Json.Serialization;

namespace UpsMode.Native;

// Everything in this file is plain data and arithmetic. The other files in this folder call Windows and the
// drivers; the tests put a made-up PC in their place (tests/FakePc.cs) and share only this file and CpuTop.cs.

/// <summary>A monitor that is part of the desktop, and its current mode.</summary>
internal class DisplayInfo
{
    /// <summary>The output of the graphics card, for example \\.\DISPLAY1.</summary>
    public string Device { get; set; } = "";
    /// <summary>The monitor itself (model + connector): stays the same after a restart.</summary>
    public string MonitorId { get; set; } = "";
    /// <summary>The model, as the monitor calls itself. Empty when it does not say (many laptop screens).</summary>
    public string Name { get; set; } = "";
    public bool Primary { get; set; }
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public int Hz { get; set; }
    public int Bpp { get; set; }
    public int Orientation { get; set; }

    /// <summary>"Main monitor (model)" in the current language. Without a model: "Main monitor (DISPLAY1)".</summary>
    [JsonIgnore]
    public string Label =>
        (Primary ? Loc.T("Основной монитор", "Main monitor") : Loc.T("Второй монитор", "Second monitor"))
        + $" ({(Name.Length > 0 ? Name : Device.TrimStart('\\', '.'))})";

    /// <summary>Is it the same monitor? By the monitor itself; by the output if one of the two has no id.</summary>
    public bool Same(DisplayInfo other) =>
        MonitorId.Length > 0 && other.MonitorId.Length > 0
            ? MonitorId.Equals(other.MonitorId, StringComparison.OrdinalIgnoreCase)
            : Device.Equals(other.Device, StringComparison.OrdinalIgnoreCase);
}

internal readonly record struct Brightness(int Current, int Max)
{
    public int Percent => Max <= 0 ? 0 : (int)Math.Round(Current * 100.0 / Max);
}

internal static partial class Displays
{
    /// <summary>
    /// Picks the refresh rate: the highest available one that is not above the wanted one.
    /// Never goes above the original rate.
    /// </summary>
    public static int PickRefresh(IReadOnlyCollection<int> rates, int requested, int original)
    {
        if (rates.Count == 0) return original;
        int cap = Math.Min(requested, original);
        // +1: drivers call 59.94 Hz both "59" and "60"
        var fit = rates.Where(r => r <= cap + 1 && r <= original).ToList();
        if (fit.Count > 0) return fit.Max();
        int lowest = rates.Min();
        return lowest < original ? lowest : original;
    }

    /// <summary>The answer of ChangeDisplaySettingsEx in words.</summary>
    public static string Explain(int code) => code switch
    {
        0 => Loc.T("успешно", "success"),
        1 => Loc.T("нужна перезагрузка", "a restart is needed"),
        -1 => Loc.T("драйвер отказал", "the driver refused"),
        -2 => Loc.T("режим не поддерживается", "the mode is not supported"),
        -3 => Loc.T("не удалось сохранить настройку", "the setting could not be saved"),
        -4 => Loc.T("неверные флаги", "wrong flags"),
        -5 => Loc.T("неверный параметр", "wrong parameter"),
        _ => Loc.T("ошибка ", "error ") + code
    };
}

internal sealed record GpuInfo(
    string Name, double PowerW, int UtilPercent,
    double LimitW, double DefaultLimitW, double MinLimitW, double MaxLimitW)
{
    /// <summary>The driver tells the limit and its range. Many laptop cards do not, their limit cannot be changed.</summary>
    public bool CanLimit => !double.IsNaN(LimitW) && !double.IsNaN(MinLimitW) && !double.IsNaN(MaxLimitW);
}

internal static partial class Nvml
{
    public const int NoPermission = 4;
    public const int Unavailable = 100;
}

internal static partial class AdminHelper
{
    public const string Command = "--set-gpu-limit";

    /// <summary>
    /// The command line for the copy of the program with administrator rights. To the milliwatt: in whole watts
    /// an original limit of 187.5 W would come back as 188 W.
    /// </summary>
    public static string[] Arguments(double watts) => [Command, watts.ToString("0.###", CultureInfo.InvariantCulture)];
}

internal static partial class PowerPlan
{
    public static readonly Guid Balanced = new("381b4222-f694-41f0-9685-ff5bb260df2e");

    /// <summary>The plan of this program: created when a profile is turned on, deleted when everything is restored.</summary>
    public static readonly Guid Ours = new("6f3c1b7e-2a94-4d5e-b8c1-0e5a7d3f9a42");

    public static readonly Guid SubProcessor = new("54533251-82be-4824-96c1-47b60b740d00");
    public static readonly Guid ProcMax = new("bc5038f7-23e0-4960-96da-33abaf5935ec");
    public static readonly Guid ProcMax1 = new("bc5038f7-23e0-4960-96da-33abaf5935ed");
    public static readonly Guid BoostMode = new("be337238-0d82-4146-a960-4f3749d470c7");
    public static readonly Guid Epp = new("36687f9e-e3a5-4dbf-b1dc-15eb381c6863");
    public static readonly Guid Epp1 = new("36687f9e-e3a5-4dbf-b1dc-15eb381c6864");

    public static readonly Guid SubVideo = new("7516b95f-f776-4464-8c53-06167f40cc99");
    public static readonly Guid VideoIdle = new("3c0bc021-c8a8-4e07-a973-6b14cbcb2b7e");

    public static readonly Guid SubSleep = new("238c9fa8-0aad-41ed-83f4-97be242c8f20");
    public static readonly Guid StandbyIdle = new("29f6c1db-86da-48c5-9fdb-f2b67b1f44da");
    public static readonly Guid HibernateIdle = new("9d7815a6-7ee4-497e-8888-515a05f02364");
}

/// <summary>A process from the system snapshot. Name is without ".exe". CpuTicks are in units of 100 ns.</summary>
internal readonly record struct ProcRow(int Pid, int ParentPid, string Name, int Session, long CpuTicks);

internal static partial class Procs
{
    /// <summary>The arguments from a command line (everything after the path of the exe).</summary>
    public static string ArgsOf(string? commandLine, string exePath)
    {
        if (string.IsNullOrWhiteSpace(commandLine)) return "";
        string cmd = commandLine.Trim();
        if (cmd.StartsWith('"'))
        {
            int end = cmd.IndexOf('"', 1);
            return end < 0 ? "" : cmd[(end + 1)..].Trim();
        }
        if (cmd.StartsWith(exePath, StringComparison.OrdinalIgnoreCase)) return cmd[exePath.Length..].Trim();
        int space = cmd.IndexOf(' ');
        return space < 0 ? "" : cmd[(space + 1)..].Trim();
    }
}
