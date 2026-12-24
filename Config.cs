using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace UpsMode;

/// <summary>A program that a profile may close (explained in profiles.json).</summary>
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

    [JsonIgnore] public string Title => Shown(Name);
    [JsonIgnore] public string TitleHint => Shown(Hint);

    /// <summary>
    /// The texts of the built-in profile follow the language of the window, whichever language the file was
    /// written in. Texts that the person has written are shown as they are.
    /// </summary>
    public static string Shown(string text) => text switch
    {
        "Дописать" or "Finish up" => Loc.T("Дописать", "Finish up"),
        "Доделать работу, пока ИБП держит" or "Finish your work while the UPS lasts"
            => Loc.T("Доделать работу, пока ИБП держит", "Finish your work while the UPS lasts"),
        _ => text
    };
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

    /// <summary>The built-in profiles.json with explanations. The file is created from it on the first start.</summary>
    public static string DefaultText(string language)
    {
        string name = language == "ru" ? "DefaultProfiles.ru.json" : "DefaultProfiles.json";
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)
            ?? throw new InvalidOperationException(name + " is missing in the program");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    /// <summary>What version 1.0 wrote on its first start (SHA-256 of the text, two builds of 1.0).</summary>
    private static readonly string[] TextsOf10 =
    [
        "4f6758b6afc70810d0468859812148215cbab6d0e908251f01f5625ea64e6758",
        "27c3d18aa2a5314cf0cf69ee77d6a1a3da82fc16065112426106c26a3edc90a0"
    ];

    /// <summary>The person has not changed anything in this profiles.json, so it may be written again in the other language.</summary>
    public static bool IsBuiltIn(string text)
    {
        string hash = Hash(text);
        return hash == Hash(DefaultText("en")) || hash == Hash(DefaultText("ru")) || TextsOf10.Contains(hash);
    }

    private static string Hash(string text) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.TrimStart('\uFEFF').Replace("\r\n", "\n").Trim())));

    public static AppConfig Parse(string text)
    {
        var cfg = JsonSerializer.Deserialize<AppConfig>(text, Json) ?? throw new InvalidDataException(Loc.T("файл пуст", "the file is empty"));
        cfg.Normalize();
        return cfg;
    }

    /// <summary>Brings a file edited by hand to safe values.</summary>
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
            p.Name = string.IsNullOrWhiteSpace(p.Name) ? Loc.T("Профиль ", "Profile ") + n : p.Name.Trim();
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

        if (Profiles.Count == 0) throw new InvalidDataException(Loc.T("в файле нет ни одного профиля", "there is not a single profile in the file"));
    }

    private static int? Clamp(int? value, int min, int max) => value is int v ? Math.Clamp(v, min, max) : null;
}

/// <summary>upsmode.json, next to profiles.json: the language of the window.</summary>
internal sealed class AppSettings
{
    public string? Language { get; set; }

    private static string PathIn(string folder) => Path.Combine(folder, "upsmode.json");

    public static bool Exists(string folder) => File.Exists(PathIn(folder));

    /// <summary>
    /// "en" or "ru". People who come from 1.0 have no upsmode.json, but they do have a profiles.json with Russian
    /// text: for them the program stays in Russian. Everybody else starts in English.
    /// </summary>
    public static string ReadLanguage(string folder)
    {
        try
        {
            if (Exists(folder))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(PathIn(folder)), AppConfig.Json)?.Language == "ru" ? "ru" : "en";
            string profiles = Path.Combine(folder, "profiles.json");
            return File.Exists(profiles) && File.ReadAllText(profiles).Any(c => c is >= 'А' and <= 'я') ? "ru" : "en";
        }
        catch { return "en"; }
    }

    public static void WriteLanguage(string folder, string language) =>
        File.WriteAllText(PathIn(folder), JsonSerializer.Serialize(new AppSettings { Language = language }, AppConfig.Json));
}
