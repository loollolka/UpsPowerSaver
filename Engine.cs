using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using UpsMode.Native;

namespace UpsMode;

internal sealed record ProfileLine(string Label, string Value);

internal sealed class SavedDisplay : DisplayInfo
{
    /// <summary>Яркость до включения профиля, %. null — монитор не отвечает по DDC/CI.</summary>
    public int? Brightness { get; set; }

    /// <summary>Монитор отключён от рабочего стола этой программой.</summary>
    public bool Detached { get; set; }

    public static SavedDisplay From(DisplayInfo d, int? brightness) => new()
    {
        Device = d.Device, MonitorId = d.MonitorId, Primary = d.Primary,
        Name = (d.Primary ? "Основной монитор" : "Второй монитор") + $" ({d.Name})",
        X = d.X, Y = d.Y, Width = d.Width, Height = d.Height, Hz = d.Hz, Bpp = d.Bpp,
        Orientation = d.Orientation, Brightness = brightness
    };
}

internal sealed class SavedApp
{
    public string Name { get; set; } = "";
    public string Mode { get; set; } = "kill";
    public string ExePath { get; set; } = "";
    public string? CommandLine { get; set; }
    public string? ReopenArgs { get; set; }
}

/// <summary>Всё, что было до включения профиля. Лежит в state.json, пока профиль включён.</summary>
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
}

/// <summary>
/// Включает профиль экономии и возвращает всё обратно.
///
/// Главное правило: перед первым изменением исходное состояние записывается в state.json,
/// поэтому вернуть «как было» можно и после перезапуска программы, и после перезагрузки ПК.
/// Каждый шаг выполняется отдельно: если один не удался, остальные всё равно применяются,
/// а причина попадает в журнал.
/// </summary>
internal sealed class Engine
{
    private const string SchemeName = "Режим ИБП";
    private const string SchemeNote = "Временная схема программы «Режим ИБП». Удаляется при возврате в обычный режим.";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "UpsMode";

    private readonly object _gate = new();

    public Engine(bool dryRun = false)
    {
        DryRun = dryRun;
        DataDir = ResolveDataDir(dryRun);
    }

    /// <summary>Режим «только план»: всё читает, но ничего не меняет и не пишет на диск.</summary>
    public bool DryRun { get; }

    public string DataDir { get; }
    public string ProfilesPath => Path.Combine(DataDir, "profiles.json");
    public string LogPath => Path.Combine(DataDir, "upsmode.log");
    private string StatePath => Path.Combine(DataDir, "state.json");

    public AppConfig Config { get; private set; } = new();
    public SavedState? State { get; private set; }

    /// <summary>Что не так с profiles.json (если программа взяла встроенные профили).</summary>
    public string? ConfigError { get; private set; }

    public event Action<string>? Logged;

    // ------------------------------------------------------------------ загрузка

    public void Load()
    {
        LoadConfig();
        try
        {
            if (File.Exists(StatePath))
                State = JsonSerializer.Deserialize<SavedState>(File.ReadAllText(StatePath), AppConfig.Json);
        }
        catch (Exception e) { Log("Не удалось прочитать state.json: " + e.Message); }
    }

    public void LoadConfig()
    {
        ConfigError = null;
        string defaults = AppConfig.DefaultText();
        try
        {
            if (!File.Exists(ProfilesPath) && !DryRun)
                File.WriteAllText(ProfilesPath, defaults, new UTF8Encoding(true));
            Config = AppConfig.Parse(File.Exists(ProfilesPath) ? File.ReadAllText(ProfilesPath) : defaults);
        }
        catch (Exception e)
        {
            ConfigError = "В profiles.json ошибка, взяты встроенные профили: " + e.Message;
            Config = AppConfig.Parse(defaults);
        }
    }

    /// <summary>Только для снимка окна: показать, как выглядит включённый профиль, ничего не меняя.</summary>
    public void FakeActive(string profileId)
    {
        if (!DryRun) return;
        var p = Config.Profiles.FirstOrDefault(x => x.Id.Equals(profileId, StringComparison.OrdinalIgnoreCase));
        if (p == null) return;
        State = new SavedState
        {
            ProfileId = p.Id, ProfileName = p.Name, AppliedAt = DateTime.Now.AddMinutes(-12), BaselineW = 104
        };
    }

    // ------------------------------------------------------------------ описание профиля

    public static List<ProfileLine> Describe(Profile p)
    {
        var lines = new List<ProfileLine>();

        string cpu = p.CpuBoost ? "с турбо" : "без турбо";
        if (p.CpuMaxPercent < 100) cpu += $", не выше {p.CpuMaxPercent} %";
        lines.Add(new("Процессор", cpu));

        if (p.GpuPowerLimitW is int g) lines.Add(new("Видеокарта", $"лимит {g} Вт, спросит права"));

        var main = new List<string>();
        if (p.PrimaryBrightness is int b) main.Add($"яркость {b} %");
        if (p.PrimaryRefreshHz is int hz) main.Add($"{hz} Гц");
        if (main.Count > 0) lines.Add(new("Монитор", string.Join(", ", main)));

        if (p.SecondaryOff) lines.Add(new("Второй монитор", "выключить"));
        else
        {
            var second = new List<string>();
            if (p.SecondaryBrightness is int sb) second.Add($"яркость {sb} %");
            if (p.SecondaryRefreshHz is int shz) second.Add($"{shz} Гц");
            if (second.Count > 0) lines.Add(new("Второй монитор", string.Join(", ", second)));
        }

        if (p.CloseApps.Count > 0) lines.Add(new("Закрыть", string.Join(", ", p.CloseApps)));

        var idle = new List<string>();
        if (p.ScreenOffMin is int s) idle.Add($"экран гаснет через {s} мин");
        if (p.HibernateIdleMin is int h) idle.Add($"гибернация через {h} мин");
        if (idle.Count > 0) lines.Add(new("Без дела", string.Join(", ", idle)));

        return lines;
    }

    // ------------------------------------------------------------------ включить профиль

    public void Apply(Profile p, double? baselineW = null)
    {
        lock (_gate)
        {
            Log(DryRun ? $"План профиля «{p.Name}» (ничего не меняю):" : $"Включаю профиль «{p.Name}»");

            var st = State ?? Capture(baselineW);
            st.ProfileId = p.Id;
            st.ProfileName = p.Name;
            st.AppliedAt = DateTime.Now;
            if (!DryRun)
            {
                State = st;
                SaveState();   // сначала запомнить «как было», и только потом что-то менять
                if (Config.RemindAfterReboot) SetAutostart(true);
            }

            Guarded("электропитание", () => ApplyPowerPlan(p, st));
            Guarded("программы", () => CloseApps(p, st));
            Guarded("мониторы", () => ApplyDisplays(p, st));
            Guarded("видеокарта", () => ApplyGpuLimit(p, st));

            SaveState();
            Log(DryRun ? "Конец плана." : "Готово. Когда дадут свет — нажмите «Вернуть как было».");
        }
    }

    private SavedState Capture(double? baselineW)
    {
        var st = new SavedState { BaselineW = baselineW, OriginalScheme = PowerPlan.Balanced };
        try
        {
            Guid active = PowerPlan.GetActive();
            if (active != PowerPlan.Ours) st.OriginalScheme = active;
            st.OriginalOverlay = PowerPlan.GetOverlay();
        }
        catch (Exception e) { Log("  ! не удалось прочитать текущую схему питания: " + e.Message); }

        try
        {
            var brightness = Displays.ReadBrightness();
            foreach (var d in Displays.Enumerate())
                st.Displays.Add(SavedDisplay.From(d, brightness.TryGetValue(d.Device, out var b) ? b.Percent : null));
        }
        catch (Exception e) { Log("  ! не удалось опросить мониторы: " + e.Message); }

        return st;
    }

    private void ApplyPowerPlan(Profile p, SavedState st)
    {
        var parts = new List<string> { p.CpuBoost ? "турбо оставлен" : "турбо выключен" };
        if (p.CpuMaxPercent < 100) parts.Add($"частота до {p.CpuMaxPercent} %");

        // Если профиль не задаёт таймер экрана — оставляем тот, что был в исходной схеме.
        uint? screenOff = p.ScreenOffMin is int minutes
            ? (uint)minutes * 60
            : PowerPlan.ReadAc(st.OriginalScheme, PowerPlan.SubVideo, PowerPlan.VideoIdle);
        if (p.ScreenOffMin is int m) parts.Add($"экран гаснет через {m} мин");

        uint hibernate = 0;
        if (p.HibernateIdleMin is int h)
        {
            if (PowerPlan.CanHibernate)
            {
                hibernate = (uint)h * 60;
                parts.Add($"гибернация через {h} мин простоя");
            }
            else Log("  ! гибернация в Windows выключена — автоматическую не ставлю");
        }

        Act("Схема питания: " + string.Join(", ", parts), () =>
        {
            PowerPlan.EnsureOurs(SchemeName, SchemeNote);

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

            // Обычный сон на ИБП опасен: батарея сядет — пропадёт всё, что было в памяти.
            // Поэтому сон выключаем, а вместо него (если задано) — гибернация, она пишет всё на диск.
            PowerPlan.Write(PowerPlan.SubSleep, PowerPlan.StandbyIdle, 0);
            PowerPlan.Write(PowerPlan.SubSleep, PowerPlan.HibernateIdle, hibernate);

            PowerPlan.SetActive(PowerPlan.Ours);

            // Режим «Лучшая производительность» перекрыл бы наши настройки — снимаем его на время.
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
                Log($"  ! «{name}»: такой программы нет в списке apps в profiles.json");
                continue;
            }

            var procs = snapshot
                .Where(r => r.Session == Procs.CurrentSession && def.Processes.Contains(r.Name, StringComparer.OrdinalIgnoreCase))
                .ToList();
            if (procs.Count == 0) continue;   // не запущена — делать нечего

            if (def.KeepIfSteamGameRunning && Procs.SteamGameRunning())
            {
                Log($"  ! {def.Name}: не закрываю — сейчас запущена игра");
                continue;
            }

            // Главный процесс — тот, чей родитель не входит в ту же программу.
            var pids = procs.Select(r => r.Pid).ToHashSet();
            var root = procs.FirstOrDefault(r => !pids.Contains(r.ParentPid));
            if (root.Pid == 0) root = procs[0];

            string? path = Procs.GetPath(root.Pid);
            if (path == null)
            {
                Log($"  ! {def.Name}: нет доступа к процессу (запущен от администратора?)");
                continue;
            }
            bool remembered = st.ClosedApps.Any(a => a.Name.Equals(def.Name, StringComparison.OrdinalIgnoreCase));

            if (def.IsCommand)
            {
                Act($"{def.Name}: ставлю на паузу (команда {def.CloseArgs})", () =>
                {
                    Start(path, def.CloseArgs ?? "");
                    if (!remembered)
                        st.ClosedApps.Add(new SavedApp { Name = def.Name, Mode = "command", ExePath = path, ReopenArgs = def.ReopenArgs });
                });
                continue;
            }

            string? commandLine = Procs.GetCommandLine(root.Pid);
            Act($"{def.Name}: закрываю", () =>
            {
                if (def.Relaunch && !remembered)
                {
                    st.ClosedApps.Add(new SavedApp { Name = def.Name, Mode = "kill", ExePath = path, CommandLine = commandLine });
                    SaveState();
                }

                if (!string.IsNullOrWhiteSpace(def.CloseArgs))
                {
                    // У программы есть свой вежливый выход — пользуемся им и не убиваем силой.
                    Start(path, def.CloseArgs);
                    if (!Procs.WaitGone(def.Processes, 15000))
                        throw new InvalidOperationException("программа ещё закрывается, подождите немного");
                    return;
                }

                Procs.Kill(root.Pid);
                Thread.Sleep(300);
                foreach (var r in Procs.Snapshot())
                {
                    if (r.Session == Procs.CurrentSession && def.Processes.Contains(r.Name, StringComparer.OrdinalIgnoreCase))
                        Procs.Kill(r.Pid);
                }
                if (!Procs.WaitGone(def.Processes, 3000))
                    throw new InvalidOperationException("закрыть не удалось (нет прав?)");
            });
        }
    }

    private void ApplyDisplays(Profile p, SavedState st)
    {
        if (st.Displays.Count == 0) return;
        var now = Displays.Enumerate();
        bool Wanted(SavedDisplay d) => d.Primary || !p.SecondaryOff;

        // 1. Какие мониторы должны быть включены
        bool topologyChanged = false;
        foreach (var d in st.Displays)
        {
            var cur = Find(now, d);
            if (cur != null && !Wanted(d))
            {
                Act($"{d.Name}: выключаю", () =>
                {
                    CheckDisplay(Displays.Detach(cur.Device), "отключение монитора");
                    d.Detached = true;
                    topologyChanged = true;
                });
            }
            else if (cur == null && Wanted(d) && d.Detached)
            {
                Act($"{d.Name}: включаю обратно", () =>
                {
                    CheckDisplay(Displays.Attach(d), "включение монитора");
                    d.Detached = false;
                    topologyChanged = true;
                });
            }
        }
        if (topologyChanged && !DryRun)
        {
            SaveState();
            CheckDisplay(Displays.Commit(), "смена набора мониторов");
            Thread.Sleep(2500);
            now = Displays.Enumerate();
        }

        // 2. Яркость — до смены частоты: пока монитор перестраивается, он подтверждает команды, но не выполняет их
        var ddc = Displays.ReadBrightness();
        foreach (var d in st.Displays.Where(Wanted))
        {
            var cur = Find(now, d);
            if (cur == null) continue;

            int? requested = d.Primary ? p.PrimaryBrightness : p.SecondaryBrightness;
            if (d.Brightness == null)
            {
                if (requested != null)
                    Log($"  ! {d.Name}: не отвечает на команды яркости (DDC/CI) — убавьте кнопками на мониторе");
                continue;
            }

            int target = requested ?? d.Brightness.Value;   // профиль не задаёт яркость — значит, исходная
            int? current = ddc.TryGetValue(cur.Device, out var b) ? b.Percent : null;
            if (current == target) continue;

            Act($"{d.Name}: яркость {(current?.ToString() ?? "?")} → {target} %", () =>
            {
                if (!SetBrightnessPatiently(cur.Device, target))
                    throw new InvalidOperationException("монитор не принял команду — убавьте кнопками на мониторе");
            });
        }

        // 3. Частота
        foreach (var d in st.Displays.Where(Wanted))
        {
            var cur = Find(now, d);
            if (cur == null) continue;

            int target = d.Hz;   // профиль не задаёт частоту — значит, исходная
            if ((d.Primary ? p.PrimaryRefreshHz : p.SecondaryRefreshHz) is int requested)
                target = Displays.PickRefresh(Displays.RefreshRates(cur.Device, cur.Width, cur.Height, cur.Bpp), requested, d.Hz);
            if (target == cur.Hz) continue;

            string note = "";
            if (DryRun)
            {
                int test = Displays.SetRefresh(cur.Device, target, true);
                note = test == 0 ? " (драйвер такой режим принимает)" : $" (драйвер против: {Displays.Explain(test)})";
            }
            Act($"{d.Name}: частота {cur.Hz} → {target} Гц{note}",
                () => CheckDisplay(Displays.SetRefresh(cur.Device, target, false), "смена частоты"));
        }
    }

    private void ApplyGpuLimit(Profile p, SavedState st)
    {
        if (p.GpuPowerLimitW is not int want) return;
        var g = Nvml.Read();
        if (g == null || double.IsNaN(g.LimitW) || double.IsNaN(g.MinLimitW))
        {
            Log("  ! Видеокарта: лимит мощности недоступен (нужна NVIDIA с драйвером)");
            return;
        }

        double target = Math.Clamp(want, g.MinLimitW, g.MaxLimitW);
        if (Math.Abs(g.LimitW - target) < 0.5) return;

        string note = Math.Abs(target - want) > 0.5 ? $" (меньше {g.MinLimitW:0} Вт эта карта не разрешает)" : "";
        Act($"Видеокарта: лимит мощности {g.LimitW:0} → {target:0} Вт{note}", () =>
        {
            st.GpuOriginalLimitW ??= g.LimitW;
            SaveState();
            SetGpuLimit(target);
        });
    }

    // ------------------------------------------------------------------ вернуть как было

    public void Restore()
    {
        lock (_gate)
        {
            var st = State;
            if (st == null)
            {
                Log("Профиль не включён — возвращать нечего.");
                return;
            }

            Log("Возвращаю всё как было");
            Guarded("электропитание", () => RestorePowerPlan(st));
            Guarded("мониторы", () => RestoreDisplays(st));
            Guarded("видеокарта", () => RestoreGpuLimit(st));
            Guarded("программы", () => ReopenApps(st));

            if (!DryRun)
            {
                State = null;
                try { File.Delete(StatePath); } catch { }
                SetAutostart(false);
            }
            Log("Готово — обычный режим.");
        }
    }

    private void RestorePowerPlan(SavedState st)
    {
        Guid target = st.OriginalScheme != PowerPlan.Ours && PowerPlan.Exists(st.OriginalScheme)
            ? st.OriginalScheme
            : PowerPlan.Balanced;

        Act($"Схема питания: снова «{PowerPlan.Name(target)}»", () =>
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

        // 1. Включить то, что выключали
        bool attached = false;
        foreach (var d in st.Displays)
        {
            if (Find(now, d) != null) continue;
            if (Act($"{d.Name}: включаю обратно", () => CheckDisplay(Displays.Attach(d), "включение монитора")))
                attached = true;
        }
        if (attached && !DryRun)
        {
            CheckDisplay(Displays.Commit(), "смена набора мониторов");
            Thread.Sleep(3000);
            now = Displays.Enumerate();

            if (st.Displays.Any(d => Find(now, d) == null))
            {
                Act("Мониторы: включаю режим «Расширить» (запасной способ)", () =>
                {
                    int rc = Displays.ExtendAll();
                    if (rc != 0) throw new InvalidOperationException("Windows вернула ошибку " + rc);
                });
                Thread.Sleep(3000);
                now = Displays.Enumerate();
            }
        }

        // 2. Яркость — до смены частоты (см. ApplyDisplays)
        var ddc = st.Displays.Any(d => d.Brightness != null) ? Displays.ReadBrightness() : [];
        foreach (var d in st.Displays)
        {
            if (d.Brightness is not int original) continue;
            var cur = Find(now, d);
            if (cur == null) continue;
            int? current = ddc.TryGetValue(cur.Device, out var b) ? b.Percent : null;
            if (current == original) continue;

            if (!Act($"{d.Name}: яркость {(current?.ToString() ?? "?")} → {original} %", () =>
                {
                    if (!SetBrightnessPatiently(cur.Device, original))
                        throw new InvalidOperationException("монитор не принял команду");
                }))
                Log($"    верните яркость кнопками на мониторе (была {original} %)");
        }

        // 3. Частота
        foreach (var d in st.Displays)
        {
            var cur = Find(now, d);
            if (cur == null)
            {
                if (!DryRun) Log($"  ! {d.Name}: включить не удалось — нажмите Win+P и выберите «Расширить»");
                continue;
            }
            if (cur.Hz == d.Hz) continue;
            Act($"{d.Name}: частота {cur.Hz} → {d.Hz} Гц",
                () => CheckDisplay(Displays.SetRefresh(cur.Device, d.Hz, false), "смена частоты"));
        }
    }

    private void RestoreGpuLimit(SavedState st)
    {
        if (st.GpuOriginalLimitW is not double original) return;
        var g = Nvml.Read();
        if (g == null || double.IsNaN(g.LimitW) || Math.Abs(g.LimitW - original) < 0.5) return;

        if (!Act($"Видеокарта: лимит мощности {g.LimitW:0} → {original:0} Вт", () => SetGpuLimit(original)))
            Log("    лимит сам станет обычным после перезагрузки ПК");
    }

    private void ReopenApps(SavedState st)
    {
        if (st.ClosedApps.Count == 0) return;
        var snapshot = Procs.Snapshot();

        foreach (var a in st.ClosedApps)
        {
            if (!File.Exists(a.ExePath))
            {
                Log($"  ! {a.Name}: файл программы не найден — запустите вручную");
                continue;
            }

            string exe = Path.GetFileNameWithoutExtension(a.ExePath);
            bool running = snapshot.Any(r => r.Session == Procs.CurrentSession && r.Name.Equals(exe, StringComparison.OrdinalIgnoreCase));

            if (a.Mode == "command")
            {
                if (running) Act($"{a.Name}: снимаю с паузы", () => Start(a.ExePath, a.ReopenArgs ?? ""));
            }
            else if (!running)
            {
                Act($"{a.Name}: запускаю снова", () => Start(a.ExePath, Procs.ArgsOf(a.CommandLine, a.ExePath)));
            }
        }
    }

    // ------------------------------------------------------------------ помощники

    /// <summary>Выполняет одно действие и пишет о нём в журнал; в режиме плана — только описывает.</summary>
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
            Log($"  ✗ {what} — {e.Message}");
            return false;
        }
    }

    private void Guarded(string section, Action action)
    {
        try { action(); }
        catch (Exception e) { Log($"  ✗ {section}: {e.Message}"); }
    }

    private static DisplayInfo? Find(List<DisplayInfo> now, SavedDisplay d)
    {
        if (d.MonitorId.Length > 0)
        {
            var byId = now.FirstOrDefault(x => x.MonitorId.Equals(d.MonitorId, StringComparison.OrdinalIgnoreCase));
            if (byId != null) return byId;
        }
        // Запасной вариант — по имени выхода, если у того монитора идентификатор не читается.
        return now.FirstOrDefault(x => x.Device.Equals(d.Device, StringComparison.OrdinalIgnoreCase)
                                       && (x.MonitorId.Length == 0 || d.MonitorId.Length == 0));
    }

    private static void CheckDisplay(int rc, string what)
    {
        if (rc != 0) throw new InvalidOperationException($"{what}: {Displays.Explain(rc)}");
    }

    /// <summary>
    /// Ставит яркость и перечитывает её у монитора: некоторые мониторы подтверждают команду,
    /// но не выполняют её. Повторяем, пока значение действительно не изменится (до ~10 секунд).
    /// </summary>
    internal static bool SetBrightnessPatiently(string device, int percent)
    {
        for (int i = 0; i < 10; i++)
        {
            if (Displays.SetBrightness(device, percent))
            {
                Thread.Sleep(400);
                if (Displays.ReadBrightness().TryGetValue(device, out var now) && Math.Abs(now.Percent - percent) <= 1)
                    return true;
            }
            Thread.Sleep(600);
        }
        return false;
    }

    /// <summary>
    /// Лимит мощности видеокарты. Windows разрешает менять его только администратору, поэтому
    /// программа запускает саму себя с повышением прав на одну эту команду (появится запрос UAC).
    /// </summary>
    private static void SetGpuLimit(double watts)
    {
        int rc = Nvml.SetLimit(watts);
        if (rc == 0) return;
        if (rc != Nvml.NoPermission) throw new InvalidOperationException("драйвер вернул ошибку " + rc);

        var psi = new ProcessStartInfo(Environment.ProcessPath!, "--set-gpu-limit " + watts.ToString("0", CultureInfo.InvariantCulture))
        {
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden
        };
        try
        {
            using var helper = Process.Start(psi) ?? throw new InvalidOperationException("не удалось запустить помощника");
            if (!helper.WaitForExit(30000)) throw new InvalidOperationException("помощник не ответил");
            if (helper.ExitCode != 0) throw new InvalidOperationException("драйвер вернул ошибку " + helper.ExitCode);
        }
        catch (Win32Exception e) when (e.NativeErrorCode == 1223)
        {
            throw new InvalidOperationException("вы отказали в запросе прав администратора");
        }
    }

    private static void Start(string exe, string args)
    {
        using var _ = Process.Start(new ProcessStartInfo(exe, args)
        {
            UseShellExecute = true,
            WorkingDirectory = Path.GetDirectoryName(exe) ?? ""
        });
    }

    /// <summary>Пока профиль включён — открываться при входе в Windows и напоминать вернуть всё обратно.</summary>
    private static void SetAutostart(bool on)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (on) key.SetValue(RunValue, $"\"{Environment.ProcessPath}\" --resume");
            else key.DeleteValue(RunValue, false);
        }
        catch { }
    }

    private void SaveState()
    {
        if (DryRun || State == null) return;
        try
        {
            string tmp = StatePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(State, AppConfig.Json), new UTF8Encoding(false));
            File.Move(tmp, StatePath, true);
        }
        catch (Exception e) { Log("  ! не удалось сохранить state.json: " + e.Message); }
    }

    private void Log(string text)
    {
        if (!DryRun)
        {
            try
            {
                var info = new FileInfo(LogPath);
                if (info.Exists && info.Length > 512 * 1024) info.Delete();
                File.AppendAllText(LogPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {text}{Environment.NewLine}", Encoding.UTF8);
            }
            catch { }
        }
        Logged?.Invoke(text);
    }

    /// <summary>Данные лежат рядом с exe; если туда нельзя писать — в %LOCALAPPDATA%\UpsMode.</summary>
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
