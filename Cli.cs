using System.Globalization;
using UpsMode.Native;

namespace UpsMode;

/// <summary>The command line, without a window. See <see cref="Help"/>.</summary>
internal static class Cli
{
    private static readonly string[] Commands =
        ["--status", "--plan", "--apply", "--restore", AdminHelper.Command, "--brightness", "--help", "-h", "/?", "--version"];

    public static bool IsCommand(string arg) => Commands.Contains(arg, StringComparer.OrdinalIgnoreCase);

    public static string Version => typeof(Cli).Assembly.GetName().Version?.ToString(3) ?? "?";

    private static string Help => Loc.T(
        """
        Режим ИБП {0}. Без команды открывается окно.

          --status             что программа видит на этом ПК (ничего не меняет)
          --plan [профиль]     что сделал бы профиль (ничего не меняет)
          --apply <профиль>    включить профиль, например: --apply write
          --restore            вернуть всё как было
          --brightness <0-100> яркость основного монитора, если он отвечает по DDC/CI
          --lang=en, --lang=ru язык только для этого запуска
        """,
        """
        UPS Mode {0}. Without a command the window opens.

          --status             what the program sees on this PC (changes nothing)
          --plan [profile]     what a profile would do (changes nothing)
          --apply <profile>    turn a profile on, for example: --apply write
          --restore            restore everything
          --brightness <0-100> brightness of the main monitor, if it answers over DDC/CI
          --lang=en, --lang=ru language for this run only
        """).Replace("{0}", Version);

    public static int Run(string[] args)
    {
        string command = args[0].ToLowerInvariant();
        if (command == AdminHelper.Command) return SetGpuLimit(args);

        using var o = ConsoleOutput.Open();
        return Run(o, command, args.ElementAtOrDefault(1));
    }

    internal static int Run(TextWriter o, string command, string? argument, string? dataDir = null)
    {
        try
        {
            switch (command)
            {
                case "--status":
                    return Status(o, Engine.Open(dryRun: true, dataDir: dataDir));

                case "--plan":
                    return Plan(o, Engine.Open(dryRun: true, o.WriteLine, dataDir), argument);

                case "--apply":
                {
                    var engine = Engine.Open(dryRun: false, o.WriteLine, dataDir);
                    var profile = FindProfile(engine, argument);
                    if (profile == null) return NoSuchProfile(o, engine);
                    engine.Apply(profile);
                    return 0;
                }

                case "--restore":
                    Engine.Open(dryRun: false, o.WriteLine, dataDir).Restore();
                    return 0;

                case "--brightness":
                {
                    Engine.Open(dryRun: true, dataDir: dataDir);   // only for the language
                    var primary = Displays.Enumerate().FirstOrDefault(d => d.Primary);
                    if (primary == null || !int.TryParse(argument, out int percent))
                    {
                        o.WriteLine(Help);
                        return 2;
                    }
                    string Now() => Displays.ReadBrightness().TryGetValue(primary.Device, out var b) ? b.Percent.ToString() : "?";
                    string before = Now();
                    bool ok = Engine.SetBrightnessPatiently(primary.Device, percent);
                    o.WriteLine(Loc.T($"{primary.Label}: яркость {before} → {Now()} %", $"{primary.Label}: brightness {before} → {Now()}%")
                        + (ok ? "" : Loc.T(" (монитор не выполнил команду)", " (the monitor did not carry out the command)")));
                    return ok ? 0 : 1;
                }

                case "--version":
                    o.WriteLine(Version);
                    return 0;

                default:
                    Engine.Open(dryRun: true, dataDir: dataDir);
                    o.WriteLine(Help);
                    return 0;
            }
        }
        catch (Exception e)
        {
            o.WriteLine(Loc.T("Ошибка: ", "Error: ") + e);
            return 1;
        }
    }

    /// <summary>
    /// The program starts itself with administrator rights only for this: to set the power limit of the graphics card.
    /// Nobody sees any output, the exit code is the answer.
    /// </summary>
    private static int SetGpuLimit(string[] args)
    {
        if (args.Length < 2 || !double.TryParse(args[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double watts))
            return 2;
        var g = Nvml.Read();
        if (g == null) return Nvml.Unavailable;
        if (g.CanLimit) watts = Math.Clamp(watts, g.MinLimitW, g.MaxLimitW);
        return Nvml.SetLimit(watts);
    }

    private static Profile? FindProfile(Engine engine, string? key) =>
        key == null
            ? null
            : engine.Config.Profiles.FirstOrDefault(p =>
                p.Id.Equals(key, StringComparison.OrdinalIgnoreCase)
                || p.Name.Equals(key, StringComparison.OrdinalIgnoreCase)
                || p.Title.Equals(key, StringComparison.OrdinalIgnoreCase));

    private static int NoSuchProfile(TextWriter o, Engine engine)
    {
        o.WriteLine(Loc.T("Нет такого профиля. Есть: ", "There is no such profile. Profiles: ") + string.Join(", ", engine.Config.Profiles.Select(p => p.Id)));
        return 2;
    }

    private static int Plan(TextWriter o, Engine engine, string? key)
    {
        if (engine.ConfigError != null) o.WriteLine(engine.ConfigError);

        var profiles = key == null ? engine.Config.Profiles : engine.Config.Profiles.Where(p => p == FindProfile(engine, key)).ToList();
        if (profiles.Count == 0) return NoSuchProfile(o, engine);
        foreach (var p in profiles)
        {
            engine.Apply(p);
            o.WriteLine();
        }
        return 0;
    }

    private static int Status(TextWriter o, Engine engine)
    {
        string yes = Loc.T("да", "yes"), no = Loc.T("нет", "no"), noAccess = Loc.T("нет доступа", "no access");
        void Title(string text) => o.WriteLine($"== {text} ==");
        void Failed(Exception e) => o.WriteLine(Loc.T("ошибка: ", "error: ") + e.Message);

        o.WriteLine($"{Loc.AppName} {Version}, {Environment.OSVersion.VersionString}");

        o.WriteLine();
        Title(Loc.T("Электропитание", "Power"));
        try
        {
            Guid active = PowerPlan.GetActive();
            o.WriteLine(Loc.T("Активная схема: ", "Active power plan: ") + $"{PowerPlan.Name(active)}  {active}");
            foreach (Guid g in PowerPlan.All())
            {
                uint? Read(Guid sub, Guid setting) => PowerPlan.ReadAc(g, sub, setting);
                uint? max = Read(PowerPlan.SubProcessor, PowerPlan.ProcMax), boost = Read(PowerPlan.SubProcessor, PowerPlan.BoostMode),
                    epp = Read(PowerPlan.SubProcessor, PowerPlan.Epp), screen = Read(PowerPlan.SubVideo, PowerPlan.VideoIdle),
                    sleep = Read(PowerPlan.SubSleep, PowerPlan.StandbyIdle), hibernate = Read(PowerPlan.SubSleep, PowerPlan.HibernateIdle);
                o.WriteLine($"  {PowerPlan.Name(g),-28} " + Loc.T(
                    $"потолок {max} %, турбо-режим {boost}, EPP {epp}, экран {screen} с, сон {sleep} с, гибернация {hibernate} с",
                    $"at most {max}%, turbo mode {boost}, EPP {epp}, screen {screen} s, sleep {sleep} s, hibernation {hibernate} s"));
            }
            Guid overlay = PowerPlan.GetOverlay();
            o.WriteLine(Loc.T("Режим питания поверх схемы: ", "Power mode on top of the plan: ") + (overlay == Guid.Empty ? no : overlay.ToString()));
            o.WriteLine(Loc.T("Схема программы существует: ", "The plan of this program exists: ") + (PowerPlan.Exists(PowerPlan.Ours) ? yes : no));
            o.WriteLine(Loc.T("Гибернация: ", "Hibernation: ") + (PowerPlan.CanHibernate ? Loc.T("доступна", "available") : Loc.T("выключена в Windows", "off in Windows")));
        }
        catch (Exception e) { Failed(e); }

        o.WriteLine();
        Title(Loc.T("Мониторы", "Monitors"));
        try
        {
            var brightness = Displays.ReadBrightness();
            foreach (var d in Displays.Enumerate())
            {
                string b = brightness.TryGetValue(d.Device, out var v)
                    ? Loc.T($"яркость {v.Percent} % ({v.Current}/{v.Max}, DDC/CI отвечает)", $"brightness {v.Percent}% ({v.Current}/{v.Max}, answers over DDC/CI)")
                    : Loc.T("яркость: по DDC/CI не отвечает", "brightness: does not answer over DDC/CI");
                o.WriteLine($"{d.Device}  {d.Label}");
                o.WriteLine(Loc.T($"    {d.Width}x{d.Height}, {d.Hz} Гц, место {d.X},{d.Y}, {b}", $"    {d.Width}x{d.Height}, {d.Hz} Hz, position {d.X},{d.Y}, {b}"));
                o.WriteLine(Loc.T("    частоты на этом разрешении: ", "    refresh rates at this resolution: ")
                    + string.Join(", ", Displays.RefreshRates(d.Device, d.Width, d.Height, d.Bpp)));
                o.WriteLine($"    id: {d.MonitorId}");
            }
        }
        catch (Exception e) { Failed(e); }

        o.WriteLine();
        Title(Loc.T("Датчики", "Sensors"));
        using (var cpu = new CpuSensors())
        {
            var top = new CpuTop();
            top.Sample(1);
            Engine.Pause(1200);
            var (power, load) = cpu.Read();
            o.WriteLine(Loc.T("Процессор: ", "Processor: ")
                + (power is double w ? Loc.T($"{w:0.0} Вт", $"{w:0.0} W") : Loc.T("датчика мощности нет", "no power sensor"))
                + Loc.T($", загрузка {load:0} %", $", load {load:0}%"));

            var g = Nvml.Read();
            o.WriteLine(Loc.T("Видеокарта: ", "Graphics card: ") + (g == null
                ? Loc.T("NVIDIA с драйвером не найдена", "no NVIDIA card with its driver")
                : g.Name + Loc.T($": {g.PowerW:0.0} Вт, загрузка {g.UtilPercent} %, ", $": {g.PowerW:0.0} W, load {g.UtilPercent}%, ")
                    + (g.CanLimit
                        ? Loc.T($"лимит {g.LimitW:0} Вт (можно {g.MinLimitW:0}-{g.MaxLimitW:0}, по умолчанию {g.DefaultLimitW:0})",
                            $"limit {g.LimitW:0} W (allowed {g.MinLimitW:0}-{g.MaxLimitW:0}, default {g.DefaultLimitW:0})")
                        : Loc.T("лимит не меняется", "the limit cannot be changed"))));

            o.WriteLine();
            Title(Loc.T("Кто грузит процессор", "What loads the processor"));
            foreach (var t in top.Sample(8))
                o.WriteLine($"  {t.Percent,5:0.0} %  {t.Name}{(t.Count > 1 ? " x" + t.Count : "")}{(t.Closable ? "" : Loc.T("  (системный)", "  (system)"))}");
        }

        o.WriteLine();
        Title(Loc.T("Программы из списка apps", "Programs from the apps list"));
        var snapshot = Procs.Snapshot();
        foreach (var app in engine.Config.Apps)
        {
            var rows = snapshot.Where(r => r.Session == Procs.CurrentSession && app.Processes.Contains(r.Name, StringComparer.OrdinalIgnoreCase)).ToList();
            if (rows.Count == 0)
            {
                o.WriteLine($"{app.Name}: " + Loc.T("не запущена", "not running"));
                continue;
            }
            var pids = rows.Select(r => r.Pid).ToHashSet();
            var root = rows.FirstOrDefault(r => !pids.Contains(r.ParentPid));
            if (root.Pid == 0) root = rows[0];
            o.WriteLine($"{app.Name}: " + Loc.T($"запущена, процессов: {rows.Count}", $"running, processes: {rows.Count}"));
            o.WriteLine(Loc.T("    путь: ", "    path: ") + (Procs.GetPath(root.Pid) ?? noAccess));
            o.WriteLine(Loc.T("    командная строка: ", "    command line: ") + (Procs.GetCommandLine(root.Pid) ?? noAccess));
        }
        o.WriteLine(Loc.T("В Steam запущена игра: ", "A Steam game is running: ") + (Procs.SteamGameRunning() ? yes : no));

        o.WriteLine();
        Title(Loc.T("Состояние", "State"));
        o.WriteLine(Loc.T("Папка данных: ", "Data folder: ") + engine.DataDir);
        if (engine.ConfigError != null) o.WriteLine(engine.ConfigError);
        if (engine.StateError != null) o.WriteLine(engine.StateError);
        o.WriteLine(Loc.T("Профили: ", "Profiles: ") + string.Join(", ", engine.Config.Profiles.Select(p => $"{p.Id} ({p.Title})")));
        o.WriteLine(engine.State is { } st
            ? Loc.T($"Сейчас: включён профиль «{st.ProfileTitle}» с {Loc.When(st.AppliedAt)}", $"Now: the profile “{st.ProfileTitle}” is on since {Loc.When(st.AppliedAt)}")
            : Loc.T("Сейчас: обычный режим", "Now: normal mode"));
        return 0;
    }
}
