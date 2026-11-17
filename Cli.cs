using System.Globalization;
using System.Text;
using UpsMode.Native;

namespace UpsMode;

/// <summary>
/// Режимы командной строки (без окна):
///   --status            что программа видит на этом ПК (ничего не меняет)
///   --plan [профиль]    что сделал бы профиль (ничего не меняет)
///   --apply профиль     включить профиль — удобно для ярлыка или горячей клавиши
///   --restore           вернуть как было
/// </summary>
internal static class Cli
{
    private static readonly string[] Commands =
        ["--status", "--plan", "--apply", "--restore", "--set-gpu-limit", "--brightness", "--help", "-h", "/?"];

    public static bool IsCommand(string arg) => Commands.Contains(arg, StringComparer.OrdinalIgnoreCase);

    public static int Run(string[] args)
    {
        using var o = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        try
        {
            switch (args[0].ToLowerInvariant())
            {
                case "--set-gpu-limit":
                    return SetGpuLimit(args);
                case "--brightness":
                {
                    // Яркость основного монитора: --brightness 40
                    var primary = Displays.Enumerate().FirstOrDefault(d => d.Primary);
                    if (primary == null || !int.TryParse(args.ElementAtOrDefault(1), out int percent)) return 2;
                    var before = Displays.ReadBrightness().TryGetValue(primary.Device, out var b) ? b.Percent.ToString() : "?";
                    bool ok = Engine.SetBrightnessPatiently(primary.Device, percent);
                    var after = Displays.ReadBrightness().TryGetValue(primary.Device, out var a) ? a.Percent.ToString() : "?";
                    o.WriteLine($"{primary.Name}: яркость {before} → {after} % ({(ok ? "получилось" : "монитор не выполнил")})");
                    return ok ? 0 : 1;
                }
                case "--status":
                    return Status(o);
                case "--plan":
                    return Plan(o, args.ElementAtOrDefault(1));
                case "--apply":
                {
                    var engine = new Engine();
                    engine.Logged += o.WriteLine;
                    engine.Load();
                    var profile = FindProfile(engine, args.ElementAtOrDefault(1));
                    if (profile == null)
                    {
                        o.WriteLine("Нет такого профиля. Есть: " + string.Join(", ", engine.Config.Profiles.Select(p => p.Id)));
                        return 2;
                    }
                    engine.Apply(profile);
                    return 0;
                }
                case "--restore":
                {
                    var engine = new Engine();
                    engine.Logged += o.WriteLine;
                    engine.Load();
                    engine.Restore();
                    return 0;
                }
                default:
                    o.WriteLine("UpsMode.exe [--status | --plan [профиль] | --apply профиль | --restore]");
                    return 0;
            }
        }
        catch (Exception e)
        {
            o.WriteLine("Ошибка: " + e);
            return 1;
        }
    }

    /// <summary>Запускается с правами администратора самой программой — только чтобы поставить лимит видеокарте.</summary>
    private static int SetGpuLimit(string[] args)
    {
        if (args.Length < 2 || !double.TryParse(args[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double watts))
            return 2;
        var g = Nvml.Read();
        if (g == null) return Nvml.Unavailable;
        if (!double.IsNaN(g.MinLimitW) && !double.IsNaN(g.MaxLimitW)) watts = Math.Clamp(watts, g.MinLimitW, g.MaxLimitW);
        return Nvml.SetLimit(watts);
    }

    private static Profile? FindProfile(Engine engine, string? key) =>
        key == null
            ? null
            : engine.Config.Profiles.FirstOrDefault(p =>
                p.Id.Equals(key, StringComparison.OrdinalIgnoreCase) || p.Name.Equals(key, StringComparison.OrdinalIgnoreCase));

    private static int Plan(TextWriter o, string? key)
    {
        var engine = new Engine(dryRun: true);
        engine.Logged += o.WriteLine;
        engine.Load();
        if (engine.ConfigError != null) o.WriteLine(engine.ConfigError);

        List<Profile> profiles = key == null
            ? engine.Config.Profiles
            : engine.Config.Profiles.Where(p => p == FindProfile(engine, key)).ToList();
        if (profiles.Count == 0)
        {
            o.WriteLine("Нет такого профиля. Есть: " + string.Join(", ", engine.Config.Profiles.Select(p => p.Id)));
            return 2;
        }
        foreach (var p in profiles)
        {
            engine.Apply(p);
            o.WriteLine();
        }
        return 0;
    }

    private static int Status(TextWriter o)
    {
        var engine = new Engine(dryRun: true);
        engine.Load();

        o.WriteLine("== Электропитание ==");
        try
        {
            Guid active = PowerPlan.GetActive();
            o.WriteLine($"Активная схема: {PowerPlan.Name(active)}  {active}");
            foreach (Guid g in PowerPlan.All())
            {
                o.WriteLine($"  {PowerPlan.Name(g),-28} потолок {PowerPlan.ReadAc(g, PowerPlan.SubProcessor, PowerPlan.ProcMax)} %, " +
                            $"турбо-режим {PowerPlan.ReadAc(g, PowerPlan.SubProcessor, PowerPlan.BoostMode)}, " +
                            $"EPP {PowerPlan.ReadAc(g, PowerPlan.SubProcessor, PowerPlan.Epp)}, " +
                            $"экран {PowerPlan.ReadAc(g, PowerPlan.SubVideo, PowerPlan.VideoIdle)} с, " +
                            $"сон {PowerPlan.ReadAc(g, PowerPlan.SubSleep, PowerPlan.StandbyIdle)} с, " +
                            $"гибернация {PowerPlan.ReadAc(g, PowerPlan.SubSleep, PowerPlan.HibernateIdle)} с");
            }
            Guid overlay = PowerPlan.GetOverlay();
            o.WriteLine("Режим питания поверх схемы: " + (overlay == Guid.Empty ? "нет" : overlay.ToString()));
            o.WriteLine("Схема программы существует: " + (PowerPlan.Exists(PowerPlan.Ours) ? "да" : "нет"));
            o.WriteLine("Гибернация: " + (PowerPlan.CanHibernate ? "доступна" : "выключена"));
        }
        catch (Exception e) { o.WriteLine("ошибка: " + e.Message); }

        o.WriteLine();
        o.WriteLine("== Мониторы ==");
        try
        {
            var brightness = Displays.ReadBrightness();
            foreach (var d in Displays.Enumerate())
            {
                string b = brightness.TryGetValue(d.Device, out var v)
                    ? $"яркость {v.Percent} % ({v.Current}/{v.Max}, DDC/CI отвечает)"
                    : "яркость: DDC/CI не отвечает";
                var rates = Displays.RefreshRates(d.Device, d.Width, d.Height, d.Bpp);
                o.WriteLine($"{d.Device}  {d.Name}{(d.Primary ? "  [основной]" : "")}");
                o.WriteLine($"    {d.Width}x{d.Height} @ {d.Hz} Гц, позиция {d.X},{d.Y}, {b}");
                o.WriteLine($"    частоты на этом разрешении: {string.Join(", ", rates)}");
                o.WriteLine($"    id: {d.MonitorId}");
            }
        }
        catch (Exception e) { o.WriteLine("ошибка: " + e.Message); }

        o.WriteLine();
        o.WriteLine("== Датчики ==");
        using (var cpu = new CpuSensors())
        {
            var top = new CpuTop();
            top.Sample(1);
            Thread.Sleep(1200);
            var (power, load) = cpu.Read();
            o.WriteLine(power is double w
                ? $"Процессор: {w:0.0} Вт, загрузка {load:0} %"
                : $"Процессор: датчика мощности нет, загрузка {load:0} %");

            var g = Nvml.Read();
            o.WriteLine(g == null
                ? "Видеокарта: NVIDIA не найдена"
                : $"Видеокарта: {g.Name}: {g.PowerW:0.0} Вт, загрузка {g.UtilPercent} %, " +
                  $"лимит {g.LimitW:0} Вт (можно {g.MinLimitW:0}–{g.MaxLimitW:0}, по умолчанию {g.DefaultLimitW:0})");

            o.WriteLine();
            o.WriteLine("== Кто грузит процессор ==");
            foreach (var t in top.Sample(8))
                o.WriteLine($"  {t.Percent,5:0.0} %  {t.Name}{(t.Count > 1 ? " x" + t.Count : "")}{(t.Closable ? "" : "  (системный)")}");
        }

        o.WriteLine();
        o.WriteLine("== Программы из списка ==");
        var snapshot = Procs.Snapshot();
        foreach (var app in engine.Config.Apps)
        {
            var rows = snapshot.Where(r => r.Session == Procs.CurrentSession && app.Processes.Contains(r.Name, StringComparer.OrdinalIgnoreCase)).ToList();
            if (rows.Count == 0)
            {
                o.WriteLine($"{app.Name}: не запущена");
                continue;
            }
            var pids = rows.Select(r => r.Pid).ToHashSet();
            var root = rows.FirstOrDefault(r => !pids.Contains(r.ParentPid));
            if (root.Pid == 0) root = rows[0];
            o.WriteLine($"{app.Name}: запущена, процессов {rows.Count}");
            o.WriteLine($"    путь: {Procs.GetPath(root.Pid) ?? "нет доступа"}");
            o.WriteLine($"    командная строка: {Procs.GetCommandLine(root.Pid) ?? "нет доступа"}");
        }
        o.WriteLine("В Steam запущена игра: " + (Procs.SteamGameRunning() ? "да" : "нет"));

        o.WriteLine();
        o.WriteLine("== Состояние ==");
        o.WriteLine("Папка данных: " + engine.DataDir);
        if (engine.ConfigError != null) o.WriteLine(engine.ConfigError);
        o.WriteLine("Профили: " + string.Join(", ", engine.Config.Profiles.Select(p => $"{p.Id} («{p.Name}»)")));
        o.WriteLine(engine.State == null
            ? "Сейчас: обычный режим"
            : $"Сейчас: включён профиль «{engine.State.ProfileName}» с {engine.State.AppliedAt:dd.MM HH:mm}");
        return 0;
    }
}
