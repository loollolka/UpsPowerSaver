using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using UpsMode.Native;
using static UpsMode.Tests.Runner;

namespace UpsMode.Tests;

/// <summary>Real turning on and restoring, with real files, on the made-up PC.</summary>
internal static class EngineTests
{
    private static Engine Open(List<string>? log = null, bool dryRun = false) => Engine.Open(dryRun, log == null ? null : log.Add, Folder);

    private static Profile First(Engine e) => e.Config.Profiles[0];

    /// <summary>profiles.json with profiles that have only these fields.</summary>
    private static void Write(params string[] profiles) => File.WriteAllText(At("profiles.json"), """
        { "apps": [
            { "name": "Wallpaper Engine", "processes": ["wallpaper64"], "mode": "command", "closeArgs": "-control stop", "reopenArgs": "-control play" },
            { "name": "Steam", "processes": ["steam"], "closeArgs": "-shutdown", "keepIfSteamGameRunning": true },
            { "name": "Discord", "processes": ["Discord"] } ],
          "profiles": [
        """ + string.Join(",", profiles) + "] }");

    // ------------------------------------------------------------------ the whole cycle

    public static void Everything_is_reduced_and_then_restored()
    {
        string before = FakePc.Everything();
        var log = new List<string>();
        var engine = Open(log);

        engine.Apply(First(engine), 79);
        var plan = FakePc.Plans[PowerPlan.Ours];
        Check.Equal(PowerPlan.Ours, FakePc.ActivePlan, "the plan of the program is active");
        Check.Equal("UPS Mode", plan.Name, "name of the plan");
        Check.Equal(0u, plan.Values[PowerPlan.BoostMode], "turbo");
        Check.Equal(70u, plan.Values[PowerPlan.ProcMax], "processor speed");
        Check.Equal(300u, plan.Values[PowerPlan.VideoIdle], "screen off after 5 min");
        Check.Equal(0u, plan.Values[PowerPlan.StandbyIdle], "no ordinary sleep");
        Check.Equal(600u, plan.Values[PowerPlan.HibernateIdle], "hibernation after 10 min");
        Check.Equal(Guid.Empty, FakePc.PowerMode, "power mode is taken off");
        Check.Equal(59, FakePc.Main.Hz, "main monitor");
        Check.Equal(75, FakePc.Second.Hz, "the second monitor is left alone");
        Check.Equal(100.0, FakePc.Gpu!.LimitW, "limit of the card");
        Check.True(FakePc.OpensAtSignIn, "opens at sign-in as a reminder");
        Check.Silent(log, "✗");

        engine.Restore();
        Check.Equal(before, FakePc.Everything(), "everything is as it was");
        Check.True(!File.Exists(At("state.json")), "state.json is gone");
        Check.True(engine.State == null, "normal mode");
        Check.Silent(log, "✗");
        Check.Equal(2, FakePc.Prompts, "administrator prompts: one on, one back");
    }

    public static void Restoring_works_after_a_restart_of_the_program()
    {
        string before = FakePc.Everything();
        var engine = Open();
        engine.Apply(First(engine));

        engine = Open();
        Check.True(engine.State != null, "the new start sees that power saving is on");
        engine.Restore();
        Check.Equal(before, FakePc.Everything(), "everything is as it was");
    }

    public static void The_original_state_is_on_the_disk_before_the_first_change()
    {
        FakePc.BeforeChange = what => Check.True(File.Exists(At("state.json")), $"“{what}” came before state.json");
        var engine = Open();
        engine.Apply(First(engine));
        Check.True(FakePc.Changes.Count > 4, "something was changed");
    }

    public static void A_plan_changes_nothing()
    {
        string before = FakePc.Everything();
        var log = new List<string>();
        var engine = Open(log, dryRun: true);
        engine.Apply(First(engine));
        engine.Restore();
        Check.Equal(before, FakePc.Everything(), "the PC");
        Check.Equal(0, FakePc.Changes.Count, "changes");
        Check.Equal(0, Directory.GetFiles(Folder).Length, "files written");
        Check.Says(log, "Main monitor (Studio 27): refresh rate 165 → 60 Hz (the driver accepts this mode)");
        Check.Says(log, "Graphics card: power limit 200 → 100 W");
    }

    public static void Programs_are_closed_and_started_again()
    {
        string At(string exe) { string p = Runner.At(exe); File.WriteAllText(p, ""); return p; }
        FakePc.Programs =
        [
            new(10, 1, At("wallpaper64.exe"), "wallpaper64.exe"),
            new(20, 1, At("steam.exe"), $"\"{At("steam.exe")}\" -silent"),
            new(30, 1, At("Discord.exe"), $"\"{At("Discord.exe")}\" --start-minimized"), new(31, 30, At("Discord.exe"), "child")
        ];
        Write("""{ "id": "a", "closeApps": ["Wallpaper Engine", "Steam", "Discord", "Nobody"] }""");
        var log = new List<string>();
        var engine = Open(log);
        engine.Apply(First(engine));
        Check.Equal("wallpaper64", string.Join(",", FakePc.Programs.Select(p => p.Name)), "still running");
        Check.Says(FakePc.Changes, "start wallpaper64 -control stop");
        Check.Says(log, "“Nobody”: there is no such program");

        engine.Restore();
        Check.Says(FakePc.Changes, "start wallpaper64 -control play");
        Check.Says(FakePc.Changes, "start steam -silent");
        Check.Says(FakePc.Changes, "start Discord --start-minimized");
    }

    public static void Steam_stays_open_while_a_game_is_running()
    {
        File.WriteAllText(At("steam.exe"), "");
        FakePc.Programs = [new(20, 1, At("steam.exe"), "steam.exe")];
        FakePc.SteamGame = true;
        Write("""{ "id": "a", "closeApps": ["Steam"] }""");
        var log = new List<string>();
        var engine = Open(log);
        engine.Apply(First(engine));
        Check.Equal(1, FakePc.Programs.Count, "Steam is running");
        Check.Says(log, "Steam: stays open, a game is running");
    }

    // ------------------------------------------------------------------ graphics card

    public static void The_limit_of_the_graphics_card_is_never_raised()
    {
        // now, minimum, maximum of the card; what the profile wants; what it must become
        foreach (var (now, min, max, want, expected) in new (double, double, double, int, double)[]
        {
            (200, 100, 220, 100, 100),   // a usual card
            (75, 60, 120, 100, 75),      // a small card that could take more
            (80, 100, 220, 100, 80),     // lowered by the person below what the driver allows now
            (120, 100, 220, 150, 120),   // lowered by the person
            (450, 150, 600, 100, 150),   // a big card does not go down to 100 W
            (200, 100, 220, 1000, 200),
            (187.5, 100, 220, 100, 100), // half a watt must not get lost on the way back
            (38.5, 30, 38.5, 30, 30),    // the maximum of the card itself is not a whole number
        })
        {
            Fresh(Folder, $"{now}-{want}");
            CultureInfo.CurrentCulture = new CultureInfo("ru-RU");   // 187,5 with a comma must not confuse the copy with administrator rights
            FakePc.Gpu = FakePc.Gpu! with { LimitW = now, MinLimitW = min, MaxLimitW = max };
            Write($$"""{ "id": "a", "gpuPowerLimitW": {{want}} }""");
            string before = FakePc.Everything();
            var engine = Open();
            engine.Apply(First(engine));
            Check.Equal(expected, FakePc.Gpu!.LimitW, $"a card at {now} W ({min}-{max}), the profile wants {want} W");
            Check.Equal(expected == now ? 0 : 1, FakePc.Prompts, "administrator prompts");
            engine.Restore();
            Check.Equal(before, FakePc.Everything(), "everything is as it was");
        }
    }

    public static void Another_profile_does_not_raise_the_limit_above_the_original()
    {
        FakePc.Gpu = FakePc.Gpu! with { LimitW = 160.5 };
        Write("""{ "id": "low", "gpuPowerLimitW": 100 }""", """{ "id": "middle", "gpuPowerLimitW": 130 }""", """{ "id": "high", "gpuPowerLimitW": 210 }""");
        var engine = Open();
        double Limit(int profile) { engine.Apply(engine.Config.Profiles[profile]); return FakePc.Gpu!.LimitW; }
        Check.Equal(100, Limit(0), "low");
        Check.Equal(130, Limit(1), "middle");
        Check.Equal(160.5, Limit(2), "high: the original limit, not more");
        Check.Equal(100, Limit(0), "low again");
        engine.Restore();
        Check.Equal(160.5, FakePc.Gpu!.LimitW, "the original limit");
    }

    public static void Declining_the_administrator_prompt_changes_only_the_limit()
    {
        FakePc.SaysNo = true;
        string before = FakePc.Everything();
        var log = new List<string>();
        var engine = Open(log);
        engine.Apply(First(engine));
        Check.Equal(200.0, FakePc.Gpu!.LimitW, "limit");
        Check.Equal(59, FakePc.Main.Hz, "the rest is done");
        Check.Says(log, "✗ Graphics card: power limit 200 → 100 W: you declined the administrator prompt");
        engine.Restore();
        Check.Equal(before, FakePc.Everything(), "everything is as it was");
        Check.Equal(1, FakePc.Prompts, "nothing to restore, so no second prompt");
    }

    // ------------------------------------------------------------------ the saved original state

    public static void Turning_on_twice_keeps_the_original_state()
    {
        string before = FakePc.Everything();
        var engine = Open();
        engine.Apply(First(engine));
        int changes = FakePc.Changes.Count(c => c.Contains("Hz"));
        engine.Apply(First(engine));
        Check.Equal(changes, FakePc.Changes.Count(c => c.Contains("Hz")), "59 Hz is 60 Hz, the monitor does not switch again");
        engine.Restore();
        Check.Equal(before, FakePc.Everything(), "everything is as it was");
    }

    public static void Turning_on_from_a_shortcut_and_then_with_the_button_keeps_the_original_state()
    {
        string before = FakePc.Everything();
        var window = Open();
        var shortcut = Open();
        shortcut.Apply(First(shortcut));
        string saved = Originals();
        var log = new List<string>();
        window.Logged += log.Add;
        window.Apply(First(window), 42);
        Check.Says(log, "Done.");
        Check.True(window.State != null, "the window knows that power saving is on");
        Check.Equal(saved, Originals(), "state.json still has the original state");
        window.Restore();
        Check.Equal(before, FakePc.Everything(), "everything is as it was");

        // Everything about the PC in state.json, without the time and the profile
        static string Originals() => Regex.Replace(File.ReadAllText(At("state.json")), "\"(appliedAt|profile\\w+)\".*", "");
    }

    public static void Two_copies_at_the_same_moment_keep_the_original_state()
    {
        string before = FakePc.Everything();
        var first = Open();
        var second = Open();
        Thread? other = null;
        // The first copy has seen that nothing is saved yet and begins to look at the PC. Right then the second one starts.
        FakePc.WhenRemembering = () =>
        {
            other = new Thread(() => second.Apply(First(second)));
            other.Start();
            other.Join(400);   // if they did not take turns, it would be ready by now and the PC would be reduced
        };
        first.Apply(First(first));
        other!.Join();
        first.Restore();
        Check.Equal(before, FakePc.Everything(), "everything is as it was");
    }

    public static void Restoring_in_another_copy_is_noticed()
    {
        var window = Open();
        window.Apply(First(window));
        Check.True(!window.RefreshState(), "nothing new");
        Open().Restore();
        Check.True(window.RefreshState() && window.State == null, "the window sees it");

        string before = FakePc.Everything();
        int changes = FakePc.Changes.Count;
        var log = new List<string>();
        window.Logged += log.Add;
        window.Restore();
        Check.Equal(changes, FakePc.Changes.Count, "nothing is restored for the second time");
        Check.Says(log, "nothing to restore");

        window.Apply(First(window));
        window.Restore();
        Check.Equal(before, FakePc.Everything(), "and it can be turned on again");
    }

    public static void The_original_state_is_kept_in_memory_if_the_disk_is_full()
    {
        Directory.CreateDirectory(At("state.json"));   // a folder with this name: the file cannot be written
        string before = FakePc.Everything();
        var log = new List<string>();
        var engine = Open(log);
        engine.Apply(First(engine));
        Check.Says(log, "do not close the program");
        engine.Apply(First(engine));
        engine.RefreshState();
        engine.Restore();
        Check.Equal(before, FakePc.Everything(), "everything is as it was");
    }

    public static void A_damaged_state_file_is_put_aside_and_shown()
    {
        File.WriteAllText(At("state.json"), new string('\0', 500));   // what a power cut can leave
        var engine = Open();
        Check.True(engine.StateError?.Contains("damaged") == true, "the window tells about it");
        Check.True(File.Exists(At("state.json.bad")) && !File.Exists(At("state.json")), "the file is put aside");
        engine.RefreshState();
        Check.True(engine.StateError != null, "and does not stop telling");
    }

    public static void A_state_file_that_cannot_be_read_is_not_overwritten()
    {
        var engine = Open();
        engine.Apply(First(engine));
        string saved = File.ReadAllText(At("state.json"));
        FakePc.Changes.Clear();
        var log = new List<string>();
        using (new FileStream(At("state.json"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var second = Open(log);
            second.Apply(First(second));
        }
        Check.Equal(0, FakePc.Changes.Count, "changes");
        Check.Equal(saved, File.ReadAllText(At("state.json")), "state.json");
        Check.Says(log, "nothing is changed");
    }

    // ------------------------------------------------------------------ monitors

    private const string OnlyMain = """{ "id": "a", "secondary": "off", "primaryRefreshHz": 60 }""";

    private static FakePc.FakeMonitor AddTv(bool on)
    {
        var tv = new FakePc.FakeMonitor { Device = @"\\.\DISPLAY3", MonitorId = @"CCC0003\3", Name = "TV", X = -1920, Width = 1920, Height = 1080, Bpp = 32, Hz = 60, Rates = [60], On = on };
        FakePc.Monitors.Add(tv);
        return tv;
    }

    public static void Only_the_monitors_turned_off_by_the_program_come_back()
    {
        AddTv(on: false);
        Write(OnlyMain);
        string before = FakePc.Everything();
        var engine = Open();
        engine.Apply(First(engine));
        Check.True(!FakePc.Second.On, "the second monitor is off");
        engine.Restore();
        Check.Equal(before, FakePc.Everything(), "the second monitor is back, the TV is still off");
        Check.Silent(FakePc.Changes, "extend");
    }

    public static void A_monitor_that_the_person_turned_off_stays_off()
    {
        var engine = Open();
        engine.Apply(First(engine));
        FakePc.Second.On = false;   // in Windows Settings, while power saving is on
        var log = new List<string>();
        engine.Logged += log.Add;
        engine.Restore();
        Check.True(!FakePc.Second.On, "the second monitor stays off");
        Check.Silent(FakePc.Changes, "extend");
        Check.Silent(FakePc.Changes, "Office 24: on");
        Check.Says(log, "Second monitor (Office 24): not connected now, skipped (its refresh rate was 75 Hz)");
        Check.Equal(165, FakePc.Main.Hz, "the main monitor is restored");
    }

    public static void The_second_way_does_not_turn_on_other_monitors()
    {
        var tv = AddTv(on: false);
        Write(OnlyMain);
        string before = FakePc.Everything();
        var log = new List<string>();
        var engine = Open(log);
        engine.Apply(First(engine));
        FakePc.Second.StaysOff = true;
        engine.Restore();
        Check.Says(FakePc.Changes, "extend");
        Check.True(FakePc.Second.On, "the second monitor is back");
        Check.True(!tv.On, "the TV was off and is off");
        Check.Says(log, "Second monitor (TV): was off before, turning it off again");
        Check.Equal(before, FakePc.Everything(), "everything is as it was");
    }

    public static void A_profile_that_keeps_the_monitors_brings_them_back()
    {
        Write(OnlyMain, """{ "id": "b", "secondary": "keep" }""");
        string before = FakePc.Everything();
        var engine = Open();
        engine.Apply(engine.Config.Profiles[0]);
        engine.Apply(engine.Config.Profiles[1]);
        Check.True(FakePc.Second.On, "on again");
        Check.Equal(165, FakePc.Main.Hz, "the second profile sets no refresh rate: the original one");
        FakePc.Second.On = false;   // and now the person turns it off
        engine.Restore();
        Check.True(!FakePc.Second.On, "off, because this time it was not the program");
        FakePc.Second.On = true;
        Check.Equal(before, FakePc.Everything(), "the rest is as it was");
    }

    public static void Brightness_goes_down_and_back()
    {
        Write("""{ "id": "a", "primaryBrightness": 30, "secondaryBrightness": 20, "secondaryRefreshHz": 60 }""");
        string before = FakePc.Everything();
        var engine = Open();
        engine.Apply(First(engine));
        Check.Equal(30, FakePc.Main.Light!.Value.Percent, "main");
        Check.Equal(20, FakePc.Second.Light!.Value.Percent, "second");
        Check.Equal(60, FakePc.Second.Hz, "second, Hz");
        engine.Restore();
        Check.Equal(before, FakePc.Everything(), "everything is as it was");
    }

    public static void The_refresh_rate_is_never_raised()
    {
        foreach (var (rates, wanted, original, expected) in new (int[], int, int, int)[]
        {
            ([59, 60, 120, 144, 165], 60, 165, 60), ([59, 60], 60, 59, 59), ([60], 60, 60, 60), ([60, 75], 144, 75, 75),
            ([100, 144], 60, 144, 100), ([100, 144], 60, 100, 100), ([50, 60], 144, 50, 50), ([], 60, 144, 144)
        })
            Check.Equal(expected, Displays.PickRefresh(rates, wanted, original), $"[{string.Join(", ", rates)}], wanted {wanted}, original {original}");
    }

    // ------------------------------------------------------------------ the card in the window

    private static string Card(Engine e, bool brightnessKnown = true) => string.Join("\n", e
        .Describe(First(e), new PcFacts(Nvml.Read(), PowerPlan.CanHibernate, Displays.Enumerate(), brightnessKnown ? Displays.ReadBrightness() : null))
        .Select(l => $"{l.Label}: {l.Value}"));

    public static void The_card_promises_only_what_this_PC_can_do()
    {
        var engine = Open();
        Check.Equal("Processor: turbo off, at most 70%\nGraphics card: limit 100 W, asks for admin rights\nMonitor: 60 Hz\n"
            + "When idle: screen off after 5 min, hibernate after 10 min", Card(engine), "a usual PC");

        FakePc.Gpu = null;
        FakePc.HibernateOn = false;
        FakePc.Main.Rates = [100, 165];
        Check.Equal("Processor: turbo off, at most 70%\nGraphics card: no change, there is no NVIDIA card\nMonitor: 100 Hz\n"
            + "When idle: screen off after 5 min, no hibernation, it is off in Windows", Card(engine), "no NVIDIA, no hibernation, no 60 Hz");

        FakePc.Reset();
        FakePc.Gpu = FakePc.Gpu! with { LimitW = 75, MinLimitW = 60 };
        Check.Says([Card(engine)], "limit stays at 75 W");
        FakePc.Gpu = FakePc.Gpu! with { LimitW = 450, MinLimitW = 150, MaxLimitW = 600 };
        Check.Says([Card(engine)], "limit 150 W");
        FakePc.Gpu = FakePc.Gpu! with { MinLimitW = double.NaN, MaxLimitW = double.NaN };
        Check.Says([Card(engine)], "no change, this card has a fixed limit");

        Write("""{ "id": "a", "primaryBrightness": 30, "secondary": "off" }""");
        engine = Open();
        Check.Says([Card(engine)], "Monitor: brightness 30%\nSecond monitor: turn off");
        FakePc.Main.Light = null;
        FakePc.Second.Plugged = false;
        Check.Says([Card(engine)], "Monitor: brightness only with its own buttons\nSecond monitor: not connected");
    }

    public static void While_power_saving_is_on_the_card_shows_the_real_limit()
    {
        FakePc.SaysNo = true;
        var engine = Open();
        engine.Apply(First(engine));
        Check.Says([Card(engine)], "Graphics card: limit 200 W");
    }

    // ------------------------------------------------------------------ language and files of version 1.0

    public static void New_people_start_in_English()
    {
        var engine = Open();
        Check.Equal("en", Loc.Code, "language");
        Check.Equal(AppConfig.DefaultText("en"), File.ReadAllText(At("profiles.json")), "profiles.json");
        Check.Says([File.ReadAllText(At("upsmode.json"))], "\"en\"");
        Check.Equal("Finish up", First(engine).Title, "profile");
        Check.True(!Regex.IsMatch(AppConfig.DefaultText("en"), "[А-Яа-я]"), "no Russian in the English file");
        Check.Equal(AppConfig.DefaultText("en").Split('\n').Length, AppConfig.DefaultText("ru").Split('\n').Length, "both files explain the same");
    }

    public static void People_who_come_from_1_0_stay_in_Russian()
    {
        string old = Resource("profiles-1.0.json");
        File.WriteAllText(At("profiles.json"), old);
        var engine = Open();
        Check.Equal("ru", Loc.Code, "language");
        Check.Equal(old, File.ReadAllText(At("profiles.json")), "their file is not touched");
        Check.Equal("Дописать", First(engine).Title, "profile");

        engine = Open();
        Check.Equal("ru", Loc.Code, "the next start");
        engine.SetLanguage("en");
        Check.Equal(AppConfig.DefaultText("en"), File.ReadAllText(At("profiles.json")), "an untouched file changes the language");
        Open();
        Check.Equal("en", Loc.Code, "after the switch");
    }

    public static void An_edited_file_is_never_rewritten()
    {
        string edited = Resource("profiles-1.0.json").Replace("\"cpuMaxPercent\": 70", "\"cpuMaxPercent\": 55");
        File.WriteAllText(At("profiles.json"), edited);
        var engine = Open();
        engine.SetLanguage("en");
        engine.SetLanguage("ru");
        engine.SetLanguage("en");
        Check.Equal(edited, File.ReadAllText(At("profiles.json")), "profiles.json");
        Check.Equal(55, First(engine).CpuMaxPercent, "their value");
        Check.Equal("Finish up", First(engine).Title, "the built-in name is shown in English");
        Check.Equal("Finish your work while the UPS lasts", First(engine).TitleHint, "and the hint");
    }

    public static void The_language_for_one_run_is_not_saved()
    {
        Loc.OneRun = "ru";
        Open();
        Check.Equal("ru", Loc.Code, "this run");
        Loc.OneRun = null;
        Open();
        Check.Equal("en", Loc.Code, "the next one");
    }

    public static void A_file_with_an_error_does_not_stop_the_program()
    {
        File.WriteAllText(At("profiles.json"), "{ \"profiles\": [ ");
        var engine = Open();
        Check.True(engine.ConfigError?.StartsWith("There is an error in profiles.json") == true, "the window tells about it");
        Check.Equal("write", First(engine).Id, "the built-in profile");
    }

    public static void Power_saving_turned_on_by_1_0_is_restored()
    {
        string before = FakePc.Everything();
        // The PC as 1.0 left it
        File.WriteAllText(At("profiles.json"), Resource("profiles-1.0.json"));
        File.WriteAllText(At("state.json"), Resource("state-1.0.json"));
        PowerPlan.EnsureOurs("Режим ИБП", "");
        PowerPlan.SetActive(PowerPlan.Ours);
        PowerPlan.SetOverlay(Guid.Empty);
        FakePc.Main.Hz = 59;
        FakePc.Gpu = FakePc.Gpu! with { LimitW = 100 };
        FakePc.OpensAtSignIn = true;

        var log = new List<string>();
        var engine = Open(log);
        Check.Equal("Дописать", engine.State?.ProfileTitle, "the profile that is on");
        Check.Equal("Основной монитор (Studio 27)", engine.State!.Displays[0].Label, "monitor");
        Loc.Set("en");
        Check.Equal("Second monitor (Office 24)", engine.State!.Displays[1].Label, "monitor in English");
        Check.Equal("Finish up", engine.State.ProfileTitle, "profile in English");
        engine.Restore();
        Check.Says(log, "Main monitor (Studio 27): refresh rate 59 → 165 Hz");
        Check.Equal(before, FakePc.Everything(), "everything is as it was");
    }

    public static void Monitor_names_of_1_0_lose_the_Russian_label()
    {
        foreach (var (old, name) in new[] { ("Основной монитор (AB 27 (2024))", "AB 27 (2024)"), ("Второй монитор (Монитор 2)", ""), ("Plain", "Plain") })
        {
            var d = new SavedDisplay { Device = @"\\.\DISPLAY2", Name = old };
            d.ReadNameOf10();
            Check.Equal(name, d.Name, old);
        }
        Check.Equal("Second monitor (DISPLAY2)", new SavedDisplay { Device = @"\\.\DISPLAY2" }.Label, "a monitor without a name");
    }

    // ------------------------------------------------------------------ command line

    public static void The_command_line_speaks_the_chosen_language()
    {
        foreach (string code in new[] { "en", "ru" })
        {
            Loc.OneRun = code;
            foreach (string command in new[] { "--status", "--plan", "--help" })
            {
                var o = new StringWriter();
                Check.Equal(0, Cli.Run(o, command, null, Folder), command);
                bool russian = Regex.IsMatch(o.ToString(), "[А-Яа-я]");
                Check.True(russian == (code == "ru") && o.ToString().Length > 100, $"{command} in {code}:\n{o}");
            }
        }
        Check.Equal(0, FakePc.Changes.Count, "changes");
        Check.Equal(0, Directory.GetFiles(Folder).Length, "files written");
    }

    public static void Commands_turn_on_and_restore()
    {
        string before = FakePc.Everything();
        var o = new StringWriter();
        Check.Equal(2, Cli.Run(o, "--apply", "nothing", Folder), "a profile that does not exist");
        Check.Says([o.ToString()], "There is no such profile. Profiles: write");
        Check.Equal(before, FakePc.Everything(), "nothing is changed");
        Check.Equal(0, Cli.Run(o, "--apply", "write", Folder), "exit code");
        Check.Equal(100.0, FakePc.Gpu!.LimitW, "limit");
        Check.Equal(0, Cli.Run(o, "--restore", null, Folder), "exit code");
        Check.Equal(before, FakePc.Everything(), "everything is as it was");
    }

    public static void The_tests_have_no_calls_to_Windows()
    {
        var calls = typeof(EngineTests).Assembly.GetTypes()
            .SelectMany(t => t.GetMethods(BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            .Where(m => m.Attributes.HasFlag(MethodAttributes.PinvokeImpl) && m.DeclaringType!.Namespace?.StartsWith("UpsMode") == true)
            .Select(m => m.Name).ToList();
        Check.Equal("", string.Join(", ", calls), "calls to Windows and drivers");
    }
}
