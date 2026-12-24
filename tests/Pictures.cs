using System.Globalization;
using System.Windows.Media;
using UpsMode.Native;
using static UpsMode.Tests.Runner;

namespace UpsMode.Tests;

/// <summary>Pictures for the README: the real window, the monitors, the card and the watts are made up.</summary>
internal static class Pictures
{
    public static void Save(string folder)
    {
        foreach (string code in new[] { "en", "ru" })
        {
            Directory.CreateDirectory(Path.Combine(folder, code));
            void Shot(MainWindow w, string name)
            {
                WindowTests.Settle();
                App.Save((System.Windows.FrameworkElement)w.Content, Path.Combine(folder, code, name + ".png"), 2);
            }

            One(code, w => Shot(w, "normal"));

            One(code, (w, e) =>
            {
                WindowTests.Wait(w.TurnOn());
                e.State!.AppliedAt = DateTime.Today.AddHours(18).AddMinutes(42);
                w.Reload();
                Shot(w, "active");
            });

            // A profile of one's own
            string text = AppConfig.DefaultText(code);
            foreach (var (old, value) in new[]
            {
                (code == "ru" ? "Дописать" : "Finish up", Loc.T("Самое нужное", "Bare minimum")),
                (code == "ru" ? "Доделать работу, пока ИБП держит" : "Finish your work while the UPS lasts", Loc.T("Один монитор, всё лишнее закрыто", "One monitor, everything extra is closed")),
                ("\"cpuMaxPercent\": 70", "\"cpuMaxPercent\": 50"), ("\"primaryBrightness\": null", "\"primaryBrightness\": 30"),
                ("\"secondary\": \"keep\"", "\"secondary\": \"off\""), ("\"closeApps\": []", "\"closeApps\": [\"Wallpaper Engine\", \"Discord\"]"),
                ("\"screenOffMin\": 5", "\"screenOffMin\": 2")
            })
                text = text.Contains(old) ? text.Replace(old, value) : throw new InvalidOperationException(old);
            One(code, w => Shot(w, "custom"), () => File.WriteAllText(At("profiles.json"), text));

            // Not for the README: how the window looks when it does not fit the screen
            One(code, w => { WindowTests.SetScreen(w, WindowTests.SmallScreen); Shot(w, "small"); });

            One(code, w => Shot(w, "without"), () => { FakePc.Gpu = null; FakePc.CpuW = null; FakePc.HibernateOn = false; });
        }
    }

    private static void One(string code, Action<MainWindow> shot, Action? prepare = null) => One(code, (w, _) => shot(w), prepare);

    private static void One(string code, Action<MainWindow, Engine> shot, Action? prepare = null)
    {
        Fresh(Folder, code);
        Loc.OneRun = code;
        Loc.Set(code);
        CultureInfo.CurrentCulture = CultureInfo.DefaultThreadCurrentCulture = new CultureInfo(code == "ru" ? "ru-RU" : "en-US");   // 6:42 PM or 18:42
        if (code == "ru")
        {
            FakePc.Plans[PowerPlan.Balanced].Name = "Сбалансированная";
            FakePc.Plans[FakePc.HighPerformance].Name = "Высокая производительность";
        }
        prepare?.Invoke();
        WindowTests.With((w, e) =>
        {
            TextOptions.SetTextFormattingMode(w, TextFormattingMode.Ideal);   // drawn twice as large
            shot(w, e);
        });
    }
}
