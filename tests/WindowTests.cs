using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using UpsMode.Native;
using static UpsMode.Tests.Runner;

namespace UpsMode.Tests;

/// <summary>The real window on the made-up PC, far outside the visible screen.</summary>
internal static class WindowTests
{
    /// <summary>1080 lines at 150 % scaling without the taskbar, in units of the window.</summary>
    internal const int SmallScreen = 672;

    internal static void With(Action<MainWindow, Engine> test)
    {
        var engine = Engine.Open(dryRun: false, dataDir: Folder);
        var window = new MainWindow(engine);
        try
        {
            App.ShowOutsideTheScreen(window);
            Settle();
            test(window, engine);
        }
        finally { window.Close(); }
    }

    /// <summary>Lets the window do everything it has planned.</summary>
    internal static void Settle() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    internal static void Wait(Task task)
    {
        var frame = new DispatcherFrame();
        task.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
        if (!task.IsCompleted) Dispatcher.PushFrame(frame);
        task.GetAwaiter().GetResult();
        Settle();
    }

    /// <summary>Every text that a person sees in the window, and its title.</summary>
    private static List<string> Texts(MainWindow window)
    {
        var texts = new List<string> { window.Title };
        void Walk(DependencyObject o)
        {
            if (o is UIElement { IsVisible: false }) return;
            if (o is TextBlock { Text.Length: > 0 } t) texts.Add(t.Text);
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++) Walk(VisualTreeHelper.GetChild(o, i));
        }
        Walk(window);
        return texts;
    }

    internal static void SetScreen(MainWindow window, int units)
    {
        FakePc.WorkHeight = (int)(units * VisualTreeHelper.GetDpi(window).DpiScaleY);
        window.Left -= 10;   // as if the window came to another monitor
        Settle();
    }

    public static void The_button_turns_on_and_restores() => With((window, engine) =>
    {
        string before = FakePc.Everything();
        Check.Says(Texts(window), "Normal mode");
        Check.Says(Texts(window), "79 W");
        Check.True(window.ApplyBtn.IsVisible && !window.RestoreBtn.IsVisible, "the yellow button");

        Wait(window.TurnOn());
        Check.Says(Texts(window), "Power saving is on since");
        Check.Says(Texts(window), "was 79 W");
        Check.Says(Texts(window), "✓ Main monitor (Studio 27): refresh rate 165 → 60 Hz");
        Check.True(!window.ApplyBtn.IsVisible && window.RestoreBtn.IsVisible, "the green button");

        Wait(window.RunBusy(engine.Restore));
        Check.Says(Texts(window), "Normal mode");
        Check.Equal(before, FakePc.Everything(), "everything is as it was");
    });

    public static void The_window_sees_what_a_shortcut_did() => With((window, _) =>
    {
        var shortcut = Engine.Open(dryRun: false, dataDir: Folder);
        shortcut.Apply(shortcut.Config.Profiles[0]);
        window.Reload();
        Settle();
        Check.True(window.RestoreBtn.IsVisible, "the green button");
        shortcut.Restore();
        window.Reload();
        Settle();
        Check.True(window.ApplyBtn.IsVisible, "the yellow button");
    });

    public static void The_language_changes_at_once_and_everywhere() => With((window, engine) =>
    {
        Wait(window.TurnOn());
        Wait(window.RunBusy(engine.Restore));   // the log is open and has text
        window.LogText.Text = "";
        Settle();
        var english = Texts(window);
        Check.True(!english.Any(t => Regex.IsMatch(t, "[А-Яа-я]")), "Russian in the English window: " + string.Join(" | ", english.Where(t => Regex.IsMatch(t, "[А-Яа-я]"))));

        window.SwitchLanguage("ru");
        Settle();
        var russian = Texts(window);
        Check.Equal(english.Count, russian.Count, "number of texts");
        string[] same = ["EN", "RU"];
        Check.Equal("", string.Join(" | ", russian.Where(t => !same.Contains(t) && !Regex.IsMatch(t, "[А-Яа-я]"))), "texts without Russian in the Russian window");
        Check.Equal("Режим ИБП", window.Title, "title");
        Check.Says(russian, "Доделать работу, пока ИБП держит");
        Check.Says([File.ReadAllText(At("upsmode.json"))], "\"ru\"");

        window.SwitchLanguage("en");
        Settle();
        Check.Equal(string.Join("\n", english), string.Join("\n", Texts(window)), "and back");
    });

    public static void Nothing_can_be_pressed_while_the_settings_are_changing() => With((window, engine) =>
    {
        var ready = new ManualResetEventSlim();
        var work = window.RunBusy(() => ready.Wait());
        Settle();
        Check.Says(Texts(window), "Applying the settings…");
        Button[] buttons = [window.ApplyBtn, window.RestoreBtn, window.HibernateBtn, window.ShutdownBtn, window.EnBtn, window.RuBtn];
        Check.True(buttons.All(b => !b.IsEnabled), "buttons are off");
        ready.Set();
        Wait(work);
        Check.True(buttons.All(b => b.IsEnabled), "buttons are on");
    });

    public static void Without_a_card_a_sensor_and_hibernation_the_window_says_so()
    {
        FakePc.Gpu = null;
        FakePc.CpuW = null;
        FakePc.HibernateOn = false;
        With((window, _) =>
        {
            var texts = Texts(window);
            Check.Equal(3, texts.Count(t => t == "—"), "dashes instead of watts");
            Check.Says(texts, "no NVIDIA card");
            Check.Says(texts, "Hibernation is off in Windows");
            Check.Silent(texts, "Hibernation saves");
            Check.True(!window.HibernateBtn.IsEnabled && window.ShutdownBtn.IsEnabled, "only Shut down works");
        });
    }

    public static void Brightness_is_not_promised_if_the_monitor_does_not_answer()
    {
        FakePc.Main.Light = null;
        File.WriteAllText(At("profiles.json"), """{ "profiles": [ { "id": "a", "primaryBrightness": 30 } ] }""");
        With((window, _) =>
        {
            for (int i = 0; i < 100 && !Texts(window).Any(t => t.Contains("buttons")); i++) { Thread.Sleep(10); Settle(); }
            Check.Says(Texts(window), "brightness only with its own buttons");
        });
    }

    public static void Errors_in_the_files_are_shown()
    {
        File.WriteAllText(At("profiles.json"), "oops");
        File.WriteAllText(At("state.json"), "oops");
        With((window, _) =>
        {
            Check.Says(Texts(window), "There is an error in profiles.json");
            Check.Says(Texts(window), "state.json is damaged");
        });
    }

    public static void The_window_fits_a_1080p_screen_at_150_percent() => With((window, _) =>
    {
        double full = window.ActualHeight;
        Check.Equal(0.0, window.Scroll.ScrollableHeight, "on a big screen nothing scrolls");
        Check.True(full > SmallScreen, $"the whole window is higher than the small screen ({full})");

        SetScreen(window, SmallScreen);
        Fits("small screen");
        Wait(window.TurnOn());
        Fits("with the log open");

        SetScreen(window, 2000);
        Check.True(window.ActualHeight > full, $"back on a big screen the window is whole again ({window.ActualHeight})");
        Check.Equal(0.0, window.Scroll.ScrollableHeight, "and nothing scrolls");

        void Fits(string what)
        {
            Check.True(window.ActualHeight <= SmallScreen + 1, $"{what}: height {window.ActualHeight}");
            Check.True(window.Scroll.ScrollableHeight > 0, $"{what}: the rest can be scrolled to");
            var button = window.ApplyBtn.IsVisible ? window.ApplyBtn : window.RestoreBtn;
            double bottom = button.TransformToAncestor(window.Scroll).Transform(new Point(0, button.ActualHeight)).Y;
            Check.True(bottom <= window.Scroll.ViewportHeight, $"{what}: the main button is visible without scrolling ({bottom} of {window.Scroll.ViewportHeight})");
        }
    });

    public static void The_window_does_not_touch_the_PC_by_itself() => With((window, _) =>
    {
        window.SwitchLanguage("ru");
        window.Reload();
        Settle();
        Check.Equal(0, FakePc.Changes.Count, "changes");
    });
}
