using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using UpsMode.Native;

namespace UpsMode;

internal sealed record ProfileLine(string Label, string Value);

/// <summary>What this PC has and can do right now. The window promises only that.</summary>
/// <param name="Brightness">Monitors that answer over DDC/CI; null: not asked yet.</param>
internal sealed record PcFacts(
    GpuInfo? Gpu, bool CanHibernate, List<DisplayInfo> Displays, IReadOnlyDictionary<string, Brightness>? Brightness = null);

internal sealed class SavedDisplay : DisplayInfo
{
    /// <summary>Brightness before the profile was turned on, %. null: the monitor does not answer over DDC/CI.</summary>
    public int? Brightness { get; set; }

    /// <summary>This program has turned the monitor off, and it is not back yet.</summary>
    public bool Detached { get; set; }

    public static SavedDisplay From(DisplayInfo d, int? brightness) => new()
    {
        Device = d.Device, MonitorId = d.MonitorId, Name = d.Name, Primary = d.Primary,
        X = d.X, Y = d.Y, Width = d.Width, Height = d.Height, Hz = d.Hz, Bpp = d.Bpp,
        Orientation = d.Orientation, Brightness = brightness
    };

    /// <summary>Version 1.0 saved the label instead of the model: "Основной монитор (model)". Only the model is kept.</summary>
    public void ReadNameOf10()
    {
        foreach (string label in new[] { "Основной монитор (", "Второй монитор (" })
            if (Name.StartsWith(label, StringComparison.Ordinal) && Name.EndsWith(')'))
                Name = Name[label.Length..^1];
        if (Regex.IsMatch(Name, @"^Монитор \d+$")) Name = "";   // 1.0 called a monitor so when it did not tell its model
    }
}

internal sealed class SavedApp
{
    public string Name { get; set; } = "";
    public string Mode { get; set; } = "kill";
    public string ExePath { get; set; } = "";
    public string? CommandLine { get; set; }
    public string? ReopenArgs { get; set; }
}

/// <summary>Everything as it was before a profile was turned on. Lies in state.json while the profile is on.</summary>
internal sealed class SavedState
{
    public string ProfileId { get; set; } = "";
    public string ProfileName { get; set; } = "";
    public DateTime AppliedAt { get; set; }
    public Guid OriginalScheme { get; set; }
    public Guid OriginalOverlay { get; set; }
    public List<SavedDisplay> Displays { get; set; } = [];
    public List<SavedApp> ClosedApps { get; set; } = [];
    public double? GpuOriginalLimitW { get; set; }
    public double? BaselineW { get; set; }

    [JsonIgnore] public string ProfileTitle => Profile.Shown(ProfileName);
}

/// <summary>
/// Turns a power saving profile on and restores everything.
///
/// The main rule: the original state is written to state.json before the first change, so everything can be
/// restored even after the program or the PC was restarted. While that file exists nobody writes another
/// "original state" over it, no matter how many times and from where a profile is turned on.
/// Every step runs on its own: if one fails, the others are still done, and the reason goes to the log.
/// </summary>
internal sealed class Engine
{
    private readonly object _gate = new();
    private DateTime _stateStamp;   // when state.json was written, as far as this copy of the program knows
    private bool _stateOnDisk;

    /// <summary>Waiting for monitors to switch over. The tests do not wait.</summary>
    internal static Action<int> Pause = Thread.Sleep;

    /// <summary>One change at a time in the whole Windows session, see <see cref="Exclusively"/>.</summary>
    internal static string GateName = @"Local\UpsMode.Changing";

    public Engine(bool dryRun = false, string? dataDir = null)
    {
        DryRun = dryRun;
        DataDir = dataDir ?? ResolveDataDir(dryRun);
        Language = AppSettings.ReadLanguage(DataDir);
    }

    /// <summary>The usual start: the saved language (or --lang for this run), then settings and state from the disk.</summary>
    public static Engine Open(bool dryRun, Action<string>? log = null, string? dataDir = null)
    {
        var engine = new Engine(dryRun, dataDir);
        if (log != null) engine.Logged += log;
        Loc.Set(Loc.OneRun ?? engine.Language);
        engine.Load();
        return engine;
    }

    /// <summary>"Only a plan": reads everything, but changes nothing and writes nothing to the disk.</summary>
    public bool DryRun { get; }

    public string DataDir { get; }
    public string ProfilesPath => Path.Combine(DataDir, "profiles.json");
    public string LogPath => Path.Combine(DataDir, "upsmode.log");
    private string StatePath => Path.Combine(DataDir, "state.json");

    /// <summary>The saved language, "en" or "ru".</summary>
    public string Language { get; private set; }

    public AppConfig Config { get; private set; } = new();
    public SavedState? State { get; private set; }

    /// <summary>What is wrong with profiles.json (then the built-in profiles are used) or with state.json.</summary>
    public string? ConfigError { get; private set; }
    public string? StateError { get; private set; }

    public event Action<string>? Logged;

    // ------------------------------------------------------------------ loading

    public void Load()
    {
        if (!DryRun && !AppSettings.Exists(DataDir)) SaveLanguage();
        LoadConfig();
        LoadState();
    }

    public void LoadConfig()
    {
        ConfigError = null;
        string defaults = AppConfig.DefaultText(Language);
        try
        {
            if (!File.Exists(ProfilesPath) && !DryRun) WriteProfiles(defaults);
            Config = AppConfig.Parse(File.Exists(ProfilesPath) ? File.ReadAllText(ProfilesPath) : defaults);
        }
        catch (Exception e)
        {
            ConfigError = Loc.T("В profiles.json ошибка, взяты встроенные профили: ", "There is an error in profiles.json, the built-in profiles are used: ") + e.Message;
            Config = AppConfig.Parse(defaults);
        }
    }

    /// <summary>
    /// Remembers the language. If the person has not edited profiles.json, it is written again with the
    /// explanations in that language; an edited file is never touched.
    /// </summary>
    public void SetLanguage(string code)
    {
        Language = code;
        Loc.Set(code);
        if (!DryRun)
        {
            SaveLanguage();
            try
            {
                if (File.Exists(ProfilesPath) && AppConfig.IsBuiltIn(File.ReadAllText(ProfilesPath)))
                    WriteProfiles(AppConfig.DefaultText(code));
            }
            catch { }   // the file stays in the other language
        }
        LoadConfig();
    }

    private void SaveLanguage()
    {
        try { AppSettings.WriteLanguage(DataDir, Language); }
        catch (Exception e) { Log(Loc.T("  ! не удалось сохранить язык: ", "  ! the language could not be saved: ") + e.Message); }
    }

    private void WriteProfiles(string text) => File.WriteAllText(ProfilesPath, text, new UTF8Encoding(true));

    /// <summary>
    /// Looks whether another copy of the program (a shortcut with --apply, for example) has turned a profile on
    /// or restored everything in the meantime. true: something has changed.
    /// </summary>
    public bool RefreshState()
    {
        if (StateStamp() == _stateStamp) return false;
        var before = State;
        LoadState();
        return !ReferenceEquals(before, State);
    }

    private DateTime StateStamp() => File.GetLastWriteTimeUtc(StatePath);   // no file: the year 1601

    private void LoadState()
    {
        string? knownError = StateError;
        void Fail(string error)
        {
            StateError = error;
            if (error != knownError) Log("  ! " + error);
        }

        _stateStamp = StateStamp();
        StateError = null;
        try
        {
            if (!File.Exists(StatePath))
            {
                // The file was there and is gone: another copy has restored everything. If it was never written
                // (the disk is full), then what is in memory is the only record of the original state.
                if (_stateOnDisk) State = null;
                _stateOnDisk = false;
                return;
            }

            using var file = new FileStream(StatePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var st = JsonSerializer.Deserialize<SavedState>(file, AppConfig.Json) ?? throw new JsonException("null");
            foreach (var d in st.Displays) d.ReadNameOf10();
            State = st;
            _stateOnDisk = true;
        }
        catch (JsonException)
        {
            if (!DryRun)
            {
                try { File.Move(StatePath, StatePath + ".bad", true); } catch { }
                _stateStamp = StateStamp();
            }
            Fail(Loc.T("Файл state.json испорчен, поэтому неизвестно, как было до экономии. Он отложен как state.json.bad.",
                "state.json is damaged, so the settings from before power saving are not known. The file was put aside as state.json.bad."));
        }
        catch (Exception e)
        {
            _stateStamp = default;   // try again next time
            Fail(Loc.T("Не удалось прочитать state.json: ", "state.json could not be read: ") + e.Message);
        }
    }

    /// <summary>Only for a picture of the window: what a profile that is on looks like. Changes nothing.</summary>
    public void FakeActive(string profileId)
    {
        if (!DryRun) return;
        var p = Config.Profiles.FirstOrDefault(x => x.Id.Equals(profileId, StringComparison.OrdinalIgnoreCase));
        if (p == null) return;
        State = new SavedState { ProfileId = p.Id, ProfileName = p.Name, AppliedAt = DateTime.Now.AddMinutes(-12), BaselineW = 104 };
    }

    // ------------------------------------------------------------------ what a profile does, for the window

    /// <summary>The lines of the card. They say what will really happen on this PC, not what the profile wishes.</summary>
    public List<ProfileLine> Describe(Profile p, PcFacts pc)
    {
        var lines = new List<ProfileLine>();

        string cpu = p.CpuBoost ? Loc.T("с турбо", "turbo on") : Loc.T("без турбо", "turbo off");
        if (p.CpuMaxPercent < 100) cpu += Loc.T($", не выше {p.CpuMaxPercent} %", $", at most {p.CpuMaxPercent}%");
        lines.Add(new(Loc.T("Процессор", "Processor"), cpu));

        if (p.GpuPowerLimitW is int want) lines.Add(new(Loc.T("Видеокарта", "Graphics card"), DescribeGpu(want, pc.Gpu)));

        // While a profile is on, the monitors as they were before it: a monitor that was turned off is not on the desktop now.
        List<DisplayInfo> monitors = State is { Displays.Count: > 0 } st ? [.. st.Displays] : pc.Displays;

        string main = DescribeMonitors(monitors.Where(d => d.Primary), p.PrimaryBrightness, p.PrimaryRefreshHz, pc);
        if (main.Length > 0) lines.Add(new(Loc.T("Монитор", "Monitor"), main));

        var others = monitors.Where(d => !d.Primary).ToList();
        if (p.SecondaryOff || p.SecondaryBrightness != null || p.SecondaryRefreshHz != null)
        {
            lines.Add(new(Loc.T("Второй монитор", "Second monitor"),
                others.Count == 0 ? Loc.T("не подключён", "not connected")
                : p.SecondaryOff ? Loc.T("выключить", "turn off")
                : DescribeMonitors(others, p.SecondaryBrightness, p.SecondaryRefreshHz, pc)));
        }

        if (p.CloseApps.Count > 0) lines.Add(new(Loc.T("Закрыть", "Close"), string.Join(", ", p.CloseApps)));

        var idle = new List<string>();
        if (p.ScreenOffMin is int s) idle.Add(Loc.T($"экран гаснет через {s} мин", $"screen off after {s} min"));
        if (p.HibernateIdleMin is int h)
            idle.Add(pc.CanHibernate
                ? Loc.T($"гибернация через {h} мин", $"hibernate after {h} min")
                : Loc.T("без гибернации, она выключена в Windows", "no hibernation, it is off in Windows"));
        if (idle.Count > 0) lines.Add(new(Loc.T("Без дела", "When idle"), string.Join(", ", idle)));

        return lines;
    }

    private string DescribeGpu(int want, GpuInfo? g)
    {
        if (g == null) return Loc.T("без изменений, карты NVIDIA нет", "no change, there is no NVIDIA card");
        if (!g.CanLimit) return Loc.T("без изменений, лимит этой карты не меняется", "no change, this card has a fixed limit");
        if (State != null) return Loc.T($"лимит {g.LimitW:0} Вт", $"limit {g.LimitW:0} W");

        double target = GpuTarget(want, g, g.LimitW);
        if (target > g.LimitW - 0.5) return Loc.T($"лимит останется {g.LimitW:0} Вт", $"limit stays at {g.LimitW:0} W");
        string text = Loc.T($"лимит {target:0} Вт", $"limit {target:0} W");
        return AdminHelper.AlreadyAdmin ? text : text + Loc.T(", спросит права", ", asks for admin rights");
    }

    private static string DescribeMonitors(IEnumerable<DisplayInfo> monitors, int? brightness, int? hz, PcFacts pc)
    {
        var list = monitors.ToList();
        var parts = new List<string>();
        if (brightness is int b)
        {
            bool answers = pc.Brightness == null || list.Any(d => pc.Brightness.ContainsKey(d.Device) || d is SavedDisplay { Brightness: not null });
            parts.Add(answers
                ? Loc.T($"яркость {b} %", $"brightness {b}%")
                : Loc.T("яркость только его кнопками", "brightness only with its own buttons"));
        }
        if (hz is int wanted)
        {
            var rates = list.Select(d => TargetHz(d, d, wanted)).Distinct().ToList();
            string rate = rates.Count == 0 ? wanted.ToString() : string.Join("/", rates);
            parts.Add(Loc.T($"{rate} Гц", $"{rate} Hz"));
        }
        return string.Join(", ", parts);
    }

    /// <summary>The refresh rate for a monitor: what the profile wants, as far as the monitor can, never above the original.</summary>
    private static int TargetHz(DisplayInfo now, DisplayInfo original, int requested)
    {
        var rates = Displays.RefreshRates(now.Device, now.Width, now.Height, now.Bpp);
        return rates.Count == 0 ? Math.Min(requested, original.Hz) : Displays.PickRefresh(rates, requested, original.Hz);
    }

    /// <summary>
    /// The limit to set: what the profile wants, within what the card allows, but never above the limit that was
    /// there before the program touched it.
    /// </summary>
    internal static double GpuTarget(double want, GpuInfo g, double original) =>
        Math.Min(Math.Clamp(want, g.MinLimitW, g.MaxLimitW), original);

    // ------------------------------------------------------------------ turning a profile on

    public void Apply(Profile p, double? baselineW = null) => Exclusively(() =>
    {
        Log(DryRun
            ? Loc.T($"План профиля «{p.Title}» (ничего не меняю):", $"Plan of “{p.Title}” (nothing is changed):")
            : Loc.T($"Включаю профиль «{p.Title}»", $"Turning on “{p.Title}”"));

        LoadState();   // a profile may have been turned on from another place: then the original state is already saved
        if (State == null && !DryRun && File.Exists(StatePath))
        {
            Log(Loc.T("  ✗ ничего не меняю, чтобы не потерять запись о том, как было", "  ✗ nothing is changed, so that the record of how it was is not lost"));
            return;
        }
        var st = State ?? Capture(baselineW);
        st.ProfileId = p.Id;
        st.ProfileName = p.Name;
        st.AppliedAt = DateTime.Now;
        if (!DryRun)
        {
            State = st;
            SaveState();   // first remember how it was, only then change anything
            if (Config.RemindAfterReboot) Autostart.Set(true);
        }

        Guarded(Loc.T("электропитание", "power"), () => ApplyPowerPlan(p, st));
        Guarded(Loc.T("программы", "programs"), () => CloseApps(p, st));
        Guarded(Loc.T("мониторы", "monitors"), () => ApplyDisplays(p, st));
        Guarded(Loc.T("видеокарта", "graphics card"), () => ApplyGpuLimit(p, st));

        SaveState();
        Log(DryRun
            ? Loc.T("Конец плана.", "End of the plan.")
            : Loc.T("Готово. Когда дадут свет, нажмите «Вернуть как было».", "Done. When the power is back, press “Restore everything”."));
    });

    private SavedState Capture(double? baselineW)
    {
        var st = new SavedState { BaselineW = baselineW, OriginalScheme = PowerPlan.Balanced };
        try
        {
            Guid active = PowerPlan.GetActive();
            if (active != PowerPlan.Ours) st.OriginalScheme = active;
            else Log(Loc.T("  ! экономия уже включена, но записи о том, как было, здесь нет (её включила копия программы из другой папки?)",
                "  ! power saving is already on, but there is no record here of how it was (turned on by a copy of the program in another folder?)"));
            st.OriginalOverlay = PowerPlan.GetOverlay();
        }
        catch (Exception e) { Log(Loc.T("  ! не удалось прочитать текущую схему питания: ", "  ! the current power plan could not be read: ") + e.Message); }

        try
        {
            var brightness = Displays.ReadBrightness();
            foreach (var d in Displays.Enumerate())
                st.Displays.Add(SavedDisplay.From(d, brightness.TryGetValue(d.Device, out var b) ? b.Percent : null));
        }
        catch (Exception e) { Log(Loc.T("  ! не удалось опросить мониторы: ", "  ! the monitors could not be read: ") + e.Message); }

        return st;
    }

    private void ApplyPowerPlan(Profile p, SavedState st)
    {
        var parts = new List<string> { p.CpuBoost ? Loc.T("турбо оставлен", "turbo stays on") : Loc.T("турбо выключен", "turbo off") };
        if (p.CpuMaxPercent < 100) parts.Add(Loc.T($"частота до {p.CpuMaxPercent} %", $"processor speed up to {p.CpuMaxPercent}%"));

        // If the profile sets no screen timer, the one from the original plan stays.
        uint? screenOff = p.ScreenOffMin is int minutes
            ? (uint)minutes * 60
            : PowerPlan.ReadAc(st.OriginalScheme, PowerPlan.SubVideo, PowerPlan.VideoIdle);
        if (p.ScreenOffMin is int m) parts.Add(Loc.T($"экран гаснет через {m} мин", $"screen off after {m} min"));

        uint hibernate = 0;
        if (p.HibernateIdleMin is int h)
        {
            if (PowerPlan.CanHibernate)
            {
                hibernate = (uint)h * 60;
                parts.Add(Loc.T($"гибернация через {h} мин простоя", $"hibernate after {h} min of no activity"));
            }
            else Log(Loc.T("  ! гибернация в Windows выключена, автоматическую не ставлю", "  ! hibernation is off in Windows, so no automatic hibernation"));
        }

        Act(Loc.T("Схема питания: ", "Power plan: ") + string.Join(", ", parts), () =>
        {
            PowerPlan.EnsureOurs(Loc.AppName, Loc.T(
                "Временная схема программы «Режим ИБП». Удаляется при возврате в обычный режим.",
                "Temporary plan of the program UPS Mode. It is deleted when everything is restored."));

            if (p.CpuBoost) PowerPlan.CopyFromBalanced(PowerPlan.SubProcessor, PowerPlan.BoostMode);
            else PowerPlan.Write(PowerPlan.SubProcessor, PowerPlan.BoostMode, 0);

            PowerPlan.Write(PowerPlan.SubProcessor, PowerPlan.ProcMax, (uint)p.CpuMaxPercent);
            PowerPlan.TryWrite(PowerPlan.SubProcessor, PowerPlan.ProcMax1, (uint)p.CpuMaxPercent);

            if (p.CpuEpp is int epp)
            {
                PowerPlan.TryWrite(PowerPlan.SubProcessor, PowerPlan.Epp, (uint)epp);
                PowerPlan.TryWrite(PowerPlan.SubProcessor, PowerPlan.Epp1, (uint)epp);
            }
            else
            {
                PowerPlan.CopyFromBalanced(PowerPlan.SubProcessor, PowerPlan.Epp);
                PowerPlan.CopyFromBalanced(PowerPlan.SubProcessor, PowerPlan.Epp1);
            }

            if (screenOff is uint seconds) PowerPlan.Write(PowerPlan.SubVideo, PowerPlan.VideoIdle, seconds);

            // Ordinary sleep is dangerous on a UPS: when the battery is empty, everything in memory is lost.
            // So sleep is off, and hibernation (if the profile asks for it) takes its place: it writes everything to the disk.
            PowerPlan.Write(PowerPlan.SubSleep, PowerPlan.StandbyIdle, 0);
            PowerPlan.Write(PowerPlan.SubSleep, PowerPlan.HibernateIdle, hibernate);

            PowerPlan.SetActive(PowerPlan.Ours);

            // The mode "Best performance" would override these settings, so it is taken off for now.
            if (PowerPlan.GetOverlay() != Guid.Empty) PowerPlan.SetOverlay(Guid.Empty);
        });
    }

    private void CloseApps(Profile p, SavedState st)
    {
        if (p.CloseApps.Count == 0) return;
        var snapshot = Procs.Snapshot();

        foreach (string name in p.CloseApps)
        {
            var def = Config.Apps.FirstOrDefault(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (def == null)
            {
                Log(Loc.T($"  ! «{name}»: такой программы нет в списке apps в profiles.json", $"  ! “{name}”: there is no such program in the apps list in profiles.json"));
                continue;
            }

            var procs = snapshot
                .Where(r => r.Session == Procs.CurrentSession && def.Processes.Contains(r.Name, StringComparer.OrdinalIgnoreCase))
                .ToList();
            if (procs.Count == 0) continue;   // not running, nothing to do

            if (def.KeepIfSteamGameRunning && Procs.SteamGameRunning())
            {
                Log(Loc.T($"  ! {def.Name}: не закрываю, сейчас запущена игра", $"  ! {def.Name}: stays open, a game is running"));
                continue;
            }

            // The main process is the one whose parent does not belong to the same program.
            var pids = procs.Select(r => r.Pid).ToHashSet();
            var root = procs.FirstOrDefault(r => !pids.Contains(r.ParentPid));
            if (root.Pid == 0) root = procs[0];

            string? path = Procs.GetPath(root.Pid);
            if (path == null)
            {
                Log(Loc.T($"  ! {def.Name}: нет доступа к процессу (запущен от администратора?)", $"  ! {def.Name}: no access to the process (is it running as administrator?)"));
                continue;
            }
            bool remembered = st.ClosedApps.Any(a => a.Name.Equals(def.Name, StringComparison.OrdinalIgnoreCase));

            if (def.IsCommand)
            {
                Act(Loc.T($"{def.Name}: ставлю на паузу (команда {def.CloseArgs})", $"{def.Name}: pausing (command {def.CloseArgs})"), () =>
                {
                    Procs.Start(path, def.CloseArgs ?? "");
                    if (!remembered)
                        st.ClosedApps.Add(new SavedApp { Name = def.Name, Mode = "command", ExePath = path, ReopenArgs = def.ReopenArgs });
                });
                continue;
            }

            string? commandLine = Procs.GetCommandLine(root.Pid);
            Act(Loc.T($"{def.Name}: закрываю", $"{def.Name}: closing"), () =>
            {
                if (def.Relaunch && !remembered)
                {
                    st.ClosedApps.Add(new SavedApp { Name = def.Name, Mode = "kill", ExePath = path, CommandLine = commandLine });
                    SaveState();
                }

                if (!string.IsNullOrWhiteSpace(def.CloseArgs))
                {
                    // The program has its own polite exit: use it and do not end the process by force.
                    Procs.Start(path, def.CloseArgs);
                    if (!Procs.WaitGone(def.Processes, 15000))
                        throw new InvalidOperationException(Loc.T("программа ещё закрывается, подождите немного", "the program is still closing, wait a little"));
                    return;
                }

                Procs.Kill(root.Pid);
                Pause(300);
                foreach (var r in Procs.Snapshot())
                {
                    if (r.Session == Procs.CurrentSession && def.Processes.Contains(r.Name, StringComparer.OrdinalIgnoreCase))
                        Procs.Kill(r.Pid);
                }
                if (!Procs.WaitGone(def.Processes, 3000))
                    throw new InvalidOperationException(Loc.T("закрыть не удалось (нет прав?)", "it could not be closed (no permission?)"));
            });
        }
    }

    private void ApplyDisplays(Profile p, SavedState st)
    {
        if (st.Displays.Count == 0) return;
        var now = Displays.Enumerate();
        bool Wanted(SavedDisplay d) => d.Primary || !p.SecondaryOff;

        // 1. Which monitors should be on
        bool changed = false;
        foreach (var d in st.Displays)
        {
            var cur = Find(now, d);
            if (cur != null && !Wanted(d))
            {
                changed |= Act(Loc.T($"{d.Label}: выключаю", $"{d.Label}: turning off"), () =>
                {
                    CheckDisplay(Displays.Detach(cur.Device), Loc.T("отключение монитора", "turning the monitor off"));
                    d.Detached = true;
                });
            }
            else if (cur == null && Wanted(d) && d.Detached) changed |= AttachBack(d);
        }
        if (changed && !DryRun)
        {
            SaveState();
            now = CommitDisplays();
            foreach (var d in st.Displays.Where(d => d.Detached && Wanted(d) && Find(now, d) != null)) d.Detached = false;
        }

        // 2. Brightness goes before the refresh rate: while a monitor switches over, it confirms commands but does not carry them out
        var ddc = Displays.ReadBrightness();
        foreach (var d in st.Displays.Where(Wanted))
        {
            var cur = Find(now, d);
            if (cur == null) continue;

            int? requested = d.Primary ? p.PrimaryBrightness : p.SecondaryBrightness;
            if (d.Brightness == null)
            {
                if (requested != null)
                    Log(Loc.T($"  ! {d.Label}: не отвечает на команды яркости (DDC/CI), убавьте кнопками на мониторе",
                        $"  ! {d.Label}: does not answer brightness commands (DDC/CI), turn it down with the buttons on the monitor"));
                continue;
            }

            int target = requested ?? d.Brightness.Value;   // the profile sets no brightness: the original one
            int? current = ddc.TryGetValue(cur.Device, out var b) ? b.Percent : null;
            if (current == target) continue;

            Act(BrightnessText(d, current, target), () =>
            {
                if (!SetBrightnessPatiently(cur.Device, target))
                    throw new InvalidOperationException(Loc.T("монитор не принял команду, убавьте кнопками на мониторе", "the monitor did not take the command, turn it down with its buttons"));
            });
        }

        // 3. Refresh rate
        foreach (var d in st.Displays.Where(Wanted))
        {
            var cur = Find(now, d);
            if (cur == null) continue;

            // The profile sets no rate: the original one
            int target = (d.Primary ? p.PrimaryRefreshHz : p.SecondaryRefreshHz) is int requested ? TargetHz(cur, d, requested) : d.Hz;
            if (Math.Abs(target - cur.Hz) <= 1) continue;   // Windows calls 59.94 Hz now "60", now "59"

            string note = "";
            if (DryRun)
            {
                int test = Displays.SetRefresh(cur.Device, target, true);
                note = test == 0
                    ? Loc.T(" (драйвер такой режим принимает)", " (the driver accepts this mode)")
                    : Loc.T($" (драйвер против: {Displays.Explain(test)})", $" (the driver objects: {Displays.Explain(test)})");
            }
            Act(RefreshText(d, cur.Hz, target) + note, () => CheckDisplay(Displays.SetRefresh(cur.Device, target, false), Loc.T("смена частоты", "changing the refresh rate")));
        }
    }

    private void ApplyGpuLimit(Profile p, SavedState st)
    {
        if (p.GpuPowerLimitW is not int want) return;
        var g = Nvml.Read();
        if (g is not { CanLimit: true })
        {
            Log(g == null
                ? Loc.T("  ! Видеокарта: лимит мощности не меняю, карты NVIDIA с драйвером нет", "  ! Graphics card: the power limit stays, there is no NVIDIA card with its driver")
                : Loc.T("  ! Видеокарта: драйвер не даёт менять лимит мощности этой карты", "  ! Graphics card: the driver does not let the power limit of this card change"));
            return;
        }

        double target = GpuTarget(want, g, st.GpuOriginalLimitW ?? g.LimitW);
        if (Math.Abs(g.LimitW - target) < 0.5)
        {
            Log(Loc.T($"  · Видеокарта: лимит мощности уже {g.LimitW:0} Вт, понижать нечего", $"  · Graphics card: the power limit is already {g.LimitW:0} W, nothing to lower"));
            return;
        }

        string note = target > want + 0.5
            ? Loc.T($" (меньше {g.MinLimitW:0} Вт эта карта не разрешает)", $" (this card does not go below {g.MinLimitW:0} W)")
            : "";
        Act(GpuText(g.LimitW, target) + note, () =>
        {
            st.GpuOriginalLimitW ??= g.LimitW;
            SaveState();
            SetGpuLimit(target);
        });
    }

    // ------------------------------------------------------------------ restoring everything

    public void Restore() => Exclusively(() =>
    {
        LoadState();
        var st = State;
        if (st == null)
        {
            Log(Loc.T("Профиль не включён, возвращать нечего.", "No profile is on, there is nothing to restore."));
            return;
        }

        Log(Loc.T("Возвращаю всё как было", "Restoring everything"));
        Guarded(Loc.T("электропитание", "power"), () => RestorePowerPlan(st));
        Guarded(Loc.T("мониторы", "monitors"), () => RestoreDisplays(st));
        Guarded(Loc.T("видеокарта", "graphics card"), () => RestoreGpuLimit(st));
        Guarded(Loc.T("программы", "programs"), () => ReopenApps(st));

        if (!DryRun)
        {
            State = null;
            try { File.Delete(StatePath); } catch { }
            _stateOnDisk = false;
            _stateStamp = StateStamp();
            Autostart.Set(false);
        }
        Log(Loc.T("Готово, обычный режим.", "Done, normal mode."));
    });

    private void RestorePowerPlan(SavedState st)
    {
        Guid target = st.OriginalScheme != PowerPlan.Ours && PowerPlan.Exists(st.OriginalScheme)
            ? st.OriginalScheme
            : PowerPlan.Balanced;

        Act(Loc.T($"Схема питания: снова «{PowerPlan.Name(target)}»", $"Power plan: back to “{PowerPlan.Name(target)}”"), () =>
        {
            PowerPlan.SetActive(target);
            if (st.OriginalOverlay != Guid.Empty) PowerPlan.SetOverlay(st.OriginalOverlay);
            if (PowerPlan.Exists(PowerPlan.Ours)) PowerPlan.Delete(PowerPlan.Ours);
        });
    }

    private void RestoreDisplays(SavedState st)
    {
        if (st.Displays.Count == 0) return;
        var now = Displays.Enumerate();

        // 1. Turn on what this program has turned off, and nothing else: a monitor that the person has
        //    unplugged or turned off in Windows stays as it is.
        var ours = st.Displays.Where(d => d.Detached && Find(now, d) == null).ToList();
        foreach (var d in ours) AttachBack(d);
        if (ours.Count > 0 && !DryRun)
        {
            var before = now;
            now = CommitDisplays();
            if (ours.Any(d => Find(now, d) == null))
            {
                Act(Loc.T("Мониторы: включаю режим «Расширить» (запасной способ)", "Monitors: turning on the “Extend” mode (the second way)"), () =>
                {
                    int rc = Displays.ExtendAll();
                    if (rc != 0) throw new InvalidOperationException(Loc.T("Windows вернула ошибку ", "Windows returned error ") + rc);
                });
                Pause(3000);
                now = Displays.Enumerate();
            }

            // “Extend” turns on every connected monitor. Those that were off before stay off.
            var extra = now.Where(x => !x.Primary && !before.Any(x.Same) && !ours.Any(x.Same)).ToList();
            foreach (var x in extra)
                Act(Loc.T($"{x.Label}: был выключен не программой, снова выключаю", $"{x.Label}: was off before, turning it off again"),
                    () => CheckDisplay(Displays.Detach(x.Device), Loc.T("отключение монитора", "turning the monitor off")));
            if (extra.Count > 0) now = CommitDisplays();
        }

        // 2. Brightness goes before the refresh rate (see ApplyDisplays)
        var ddc = st.Displays.Any(d => d.Brightness != null) ? Displays.ReadBrightness() : [];
        foreach (var d in st.Displays)
        {
            if (d.Brightness is not int original) continue;
            var cur = Find(now, d);
            if (cur == null) continue;
            int? current = ddc.TryGetValue(cur.Device, out var b) ? b.Percent : null;
            if (current == original) continue;

            if (!Act(BrightnessText(d, current, original), () =>
                {
                    if (!SetBrightnessPatiently(cur.Device, original))
                        throw new InvalidOperationException(Loc.T("монитор не принял команду", "the monitor did not take the command"));
                }))
                Log(Loc.T($"    верните яркость кнопками на мониторе (была {original} %)", $"    set the brightness with the buttons on the monitor (it was {original}%)"));
        }

        // 3. Refresh rate
        foreach (var d in st.Displays)
        {
            var cur = Find(now, d);
            if (cur == null)
            {
                if (DryRun) continue;
                Log(d.Detached
                    ? Loc.T($"  ! {d.Label}: включить не удалось, нажмите Win+P и выберите «Расширить»", $"  ! {d.Label}: could not be turned on, press Win+P and choose “Extend”")
                    : Loc.T($"  ! {d.Label}: сейчас не подключён, пропускаю (частота была {d.Hz} Гц)", $"  ! {d.Label}: not connected now, skipped (its refresh rate was {d.Hz} Hz)"));
                continue;
            }
            if (cur.Hz == d.Hz) continue;
            Act(RefreshText(d, cur.Hz, d.Hz), () => CheckDisplay(Displays.SetRefresh(cur.Device, d.Hz, false), Loc.T("смена частоты", "changing the refresh rate")));
        }
    }

    private void RestoreGpuLimit(SavedState st)
    {
        if (st.GpuOriginalLimitW is not double original) return;
        var g = Nvml.Read();
        if (g == null || double.IsNaN(g.LimitW) || Math.Abs(g.LimitW - original) < 0.5) return;

        if (!Act(GpuText(g.LimitW, original), () => SetGpuLimit(original)))
            Log(Loc.T("    лимит сам станет обычным после перезагрузки ПК", "    the limit goes back to normal by itself after the PC is restarted"));
    }

    private void ReopenApps(SavedState st)
    {
        if (st.ClosedApps.Count == 0) return;
        var snapshot = Procs.Snapshot();

        foreach (var a in st.ClosedApps)
        {
            if (!File.Exists(a.ExePath))
            {
                Log(Loc.T($"  ! {a.Name}: файл программы не найден, запустите вручную", $"  ! {a.Name}: the program file was not found, start it yourself"));
                continue;
            }

            string exe = Path.GetFileNameWithoutExtension(a.ExePath);
            bool running = snapshot.Any(r => r.Session == Procs.CurrentSession && r.Name.Equals(exe, StringComparison.OrdinalIgnoreCase));

            if (a.Mode == "command")
            {
                if (running) Act(Loc.T($"{a.Name}: снимаю с паузы", $"{a.Name}: resuming"), () => Procs.Start(a.ExePath, a.ReopenArgs ?? ""));
            }
            else if (!running)
            {
                Act(Loc.T($"{a.Name}: запускаю снова", $"{a.Name}: starting again"), () => Procs.Start(a.ExePath, Procs.ArgsOf(a.CommandLine, a.ExePath)));
            }
        }
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>
    /// The window and a shortcut with --apply are two copies of the program. They take turns, so that the second one
    /// cannot take the half reduced state of the first one for the original.
    /// </summary>
    private void Exclusively(Action action)
    {
        lock (_gate)
        {
            if (DryRun) { action(); return; }

            Mutex turn;
            try { turn = new Mutex(false, GateName); }
            catch (UnauthorizedAccessException) { turn = new Mutex(); }   // the other copy runs as administrator, there is no way to ask it

            using var _ = turn;
            bool mine;
            try { mine = turn.WaitOne(TimeSpan.FromMinutes(2)); }
            catch (AbandonedMutexException) { mine = true; }   // the other copy was closed halfway, state.json tells how it was
            if (!mine)
            {
                Log(Loc.T("  ✗ другая копия программы ещё меняет настройки, попробуйте позже", "  ✗ another copy of the program is still changing the settings, try again later"));
                return;
            }
            try { action(); }
            finally { turn.ReleaseMutex(); }
        }
    }

    /// <summary>Does one thing and writes it to the log; in the plan mode only describes it.</summary>
    private bool Act(string what, Action action)
    {
        if (DryRun)
        {
            Log("  · " + what);
            return true;
        }
        try
        {
            action();
            Log("  ✓ " + what);
            return true;
        }
        catch (Exception e)
        {
            Log($"  ✗ {what}: {e.Message}");
            return false;
        }
    }

    private void Guarded(string section, Action action)
    {
        try { action(); }
        catch (Exception e) { Log($"  ✗ {section}: {e.Message}"); }
    }

    private static string RefreshText(DisplayInfo d, int from, int to) =>
        Loc.T($"{d.Label}: частота {from} → {to} Гц", $"{d.Label}: refresh rate {from} → {to} Hz");

    private static string BrightnessText(DisplayInfo d, int? from, int to) =>
        Loc.T($"{d.Label}: яркость {from?.ToString() ?? "?"} → {to} %", $"{d.Label}: brightness {from?.ToString() ?? "?"} → {to}%");

    private static string GpuText(double from, double to) =>
        Loc.T($"Видеокарта: лимит мощности {from:0} → {to:0} Вт", $"Graphics card: power limit {from:0} → {to:0} W");

    private static DisplayInfo? Find(List<DisplayInfo> now, SavedDisplay d) => now.FirstOrDefault(d.Same);

    private bool AttachBack(SavedDisplay d) =>
        Act(Loc.T($"{d.Label}: включаю обратно", $"{d.Label}: turning back on"),
            () => CheckDisplay(Displays.Attach(d), Loc.T("включение монитора", "turning the monitor on")));

    /// <summary>Applies the monitors that were turned on or off and waits until Windows has rebuilt the desktop.</summary>
    private List<DisplayInfo> CommitDisplays()
    {
        int rc = Displays.Commit();
        if (rc != 0) Log($"  ✗ {Loc.T("смена набора мониторов", "changing the set of monitors")}: {Displays.Explain(rc)}");
        Pause(3000);
        return Displays.Enumerate();
    }

    private static void CheckDisplay(int rc, string what)
    {
        if (rc != 0) throw new InvalidOperationException($"{what}: {Displays.Explain(rc)}");
    }

    /// <summary>
    /// Sets the brightness and reads it back: some monitors confirm the command but do not carry it out.
    /// Repeats until the value has really changed (up to about 10 seconds).
    /// </summary>
    internal static bool SetBrightnessPatiently(string device, int percent)
    {
        for (int i = 0; i < 10; i++)
        {
            if (Displays.SetBrightness(device, percent))
            {
                Pause(400);
                if (Displays.ReadBrightness().TryGetValue(device, out var now) && Math.Abs(now.Percent - percent) <= 1)
                    return true;
            }
            Pause(600);
        }
        return false;
    }

    /// <summary>
    /// The power limit of the graphics card. Windows lets only an administrator change it, so the program starts
    /// itself with administrator rights just for this one command (the UAC prompt appears).
    /// </summary>
    private static void SetGpuLimit(double watts)
    {
        int rc = Nvml.SetLimit(watts);
        if (rc == 0) return;
        if (rc != Nvml.NoPermission) throw new InvalidOperationException(Loc.T("драйвер вернул ошибку ", "the driver returned error ") + rc);
        AdminHelper.SetGpuLimit(watts);
    }

    private void SaveState()
    {
        if (DryRun || State == null) return;
        try
        {
            string tmp = StatePath + ".tmp";
            // Straight to the disk, past the caches: the battery can run out at any moment.
            using (var file = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                JsonSerializer.Serialize(file, State, AppConfig.Json);
                file.Flush(true);
            }
            File.Move(tmp, StatePath, true);
            _stateOnDisk = true;
            _stateStamp = StateStamp();
        }
        catch (Exception e)
        {
            Log(Loc.T("  ! не удалось сохранить state.json, не закрывайте программу, пока не вернёте всё как было: ",
                "  ! state.json could not be saved, do not close the program until you have restored everything: ") + e.Message);
        }
    }

    private void Log(string text)
    {
        if (!DryRun)
        {
            try
            {
                var info = new FileInfo(LogPath);
                if (info.Exists && info.Length > 512 * 1024) info.Delete();
                string time = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                File.AppendAllText(LogPath, $"{time}  {text}{Environment.NewLine}", Encoding.UTF8);
            }
            catch { }
        }
        Logged?.Invoke(text);
    }

    /// <summary>The data lies next to the exe; if that folder cannot be written to, in %LOCALAPPDATA%\UpsMode.</summary>
    private static string ResolveDataDir(bool dryRun)
    {
        string exeDir = AppContext.BaseDirectory;
        string fallback = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UpsMode");

        if (dryRun)
            return !File.Exists(Path.Combine(exeDir, "profiles.json")) && File.Exists(Path.Combine(fallback, "profiles.json"))
                ? fallback
                : exeDir;

        try
        {
            string probe = Path.Combine(exeDir, ".upsmode-write-test");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return exeDir;
        }
        catch
        {
            Directory.CreateDirectory(fallback);
            return fallback;
        }
    }
}
