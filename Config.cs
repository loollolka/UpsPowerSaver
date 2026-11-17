using System.Reflection;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace UpsMode;

/// <summary>Программа, которую профиль может закрыть (см. пояснения в profiles.json).</summary>
internal sealed class AppDef
{
    public string Name { get; set; } = "";
    public List<string> Processes { get; set; } = [];
    public string Mode { get; set; } = "kill";
    public string? CloseArgs { get; set; }
    public string? ReopenArgs { get; set; }
    public bool Relaunch { get; set; } = true;
    public bool KeepIfSteamGameRunning { get; set; }

    [JsonIgnore] public bool IsCommand => Mode == "command";
}

internal sealed class Profile
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Hint { get; set; } = "";
    public bool CpuBoost { get; set; }
    public int CpuMaxPercent { get; set; } = 100;
    public int? CpuEpp { get; set; }
    public int? GpuPowerLimitW { get; set; }
    public int? PrimaryBrightness { get; set; }
    public int? PrimaryRefreshHz { get; set; }
    public string Secondary { get; set; } = "keep";
    public int? SecondaryBrightness { get; set; }
    public int? SecondaryRefreshHz { get; set; }
    public List<string> CloseApps { get; set; } = [];
    public int? ScreenOffMin { get; set; }
    public int? HibernateIdleMin { get; set; }

    [JsonIgnore] public bool SecondaryOff => Secondary == "off";
}

internal sealed class AppConfig
{
    public bool RemindAfterReboot { get; set; } = true;
    public List<AppDef> Apps { get; set; } = [];
    public List<Profile> Profiles { get; set; } = [];

    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <summary>Встроенный profiles.json с пояснениями — из него же создаётся файл при первом запуске.</summary>
    public static string DefaultText()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("DefaultProfiles.json")
            ?? throw new InvalidOperationException("в сборке нет встроенных профилей");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    public static AppConfig Parse(string text)
    {
        var cfg = JsonSerializer.Deserialize<AppConfig>(text, Json) ?? throw new InvalidDataException("файл пуст");
        cfg.Normalize();
        return cfg;
    }

    /// <summary>Приводит вручную отредактированный файл к безопасным значениям.</summary>
    private void Normalize()
    {
        Apps ??= [];
        Profiles ??= [];

        foreach (var a in Apps)
        {
            a.Name = (a.Name ?? "").Trim();
            a.Mode = (a.Mode ?? "kill").Trim().ToLowerInvariant();
            a.Processes = (a.Processes ?? [])
                .Select(s => (s ?? "").Trim())
                .Select(s => s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? s[..^4] : s)
                .Where(s => s.Length > 0)
                .ToList();
        }
        Apps.RemoveAll(a => a.Name.Length == 0 || a.Processes.Count == 0);

        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int n = 0;
        foreach (var p in Profiles)
        {
            n++;
            p.Name = string.IsNullOrWhiteSpace(p.Name) ? "Профиль " + n : p.Name.Trim();
            p.Id = string.IsNullOrWhiteSpace(p.Id) ? "profile" + n : p.Id.Trim();
            if (!ids.Add(p.Id)) { p.Id += "-" + n; ids.Add(p.Id); }
            p.Hint = (p.Hint ?? "").Trim();
            p.Secondary = (p.Secondary ?? "keep").Trim().ToLowerInvariant();
            p.CloseApps = (p.CloseApps ?? []).Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).ToList();

            p.CpuMaxPercent = Math.Clamp(p.CpuMaxPercent, 30, 100);
            p.CpuEpp = Clamp(p.CpuEpp, 0, 100);
            p.GpuPowerLimitW = Clamp(p.GpuPowerLimitW, 30, 1000);
            p.PrimaryBrightness = Clamp(p.PrimaryBrightness, 0, 100);
            p.SecondaryBrightness = Clamp(p.SecondaryBrightness, 0, 100);
            p.PrimaryRefreshHz = Clamp(p.PrimaryRefreshHz, 24, 1000);
            p.SecondaryRefreshHz = Clamp(p.SecondaryRefreshHz, 24, 1000);
            p.ScreenOffMin = Clamp(p.ScreenOffMin, 1, 600);
            p.HibernateIdleMin = Clamp(p.HibernateIdleMin, 1, 600);
        }

        if (Profiles.Count == 0) throw new InvalidDataException("в файле нет ни одного профиля");
    }

    private static int? Clamp(int? value, int min, int max) => value is int v ? Math.Clamp(v, min, max) : null;
}
