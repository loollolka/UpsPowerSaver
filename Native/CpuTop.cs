using System.Diagnostics;

namespace UpsMode.Native;

internal sealed record TopItem(string Name, double Percent, int Count, bool Closable);

/// <summary>Who loads the processor most right now, by the difference between two snapshots.</summary>
internal sealed class CpuTop
{
    private Dictionary<int, ProcRow> _prev = [];
    private long _prevStamp;

    /// <summary>System processes and the Windows shell.</summary>
    private static readonly HashSet<string> Protected = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Idle", "Registry", "Memory Compression", "Secure System", "smss", "csrss", "wininit",
        "winlogon", "services", "lsass", "lsaiso", "svchost", "fontdrvhost", "dwm", "explorer", "sihost",
        "taskhostw", "ctfmon", "RuntimeBroker", "SearchHost", "StartMenuExperienceHost",
        "ShellExperienceHost", "TextInputHost", "ApplicationFrameHost", "conhost", "dllhost", "audiodg",
        "MsMpEng", "NisSrv", "SecurityHealthService", "SecurityHealthSystray", "WUDFHost", "spoolsv",
        "SearchIndexer", "LockApp", "WmiPrvSE", "UpsMode"
    };

    public List<TopItem> Sample(int take)
    {
        var rows = Procs.Snapshot();
        long stamp = Stopwatch.GetTimestamp();
        var prev = _prev;
        long prevStamp = _prevStamp;

        var current = new Dictionary<int, ProcRow>(rows.Count);
        foreach (var r in rows) current[r.Pid] = r;
        _prev = current;
        _prevStamp = stamp;

        if (prev.Count == 0) return [];
        double elapsed = (stamp - prevStamp) * 1e7 / Stopwatch.Frequency;   // in the same units of 100 ns
        if (elapsed <= 0) return [];
        double capacity = elapsed * Environment.ProcessorCount;
        int me = Environment.ProcessId;

        return rows
            .Where(r => r.Pid != 0)
            .Select(r => (Row: r, Delta: prev.TryGetValue(r.Pid, out var old) && old.Name == r.Name
                ? Math.Max(0, r.CpuTicks - old.CpuTicks)
                : 0L))
            .GroupBy(x => x.Row.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => new TopItem(
                g.Key,
                g.Sum(x => x.Delta) * 100.0 / capacity,
                g.Count(),
                !Protected.Contains(g.Key)
                    && g.Any(x => x.Row.Session == Procs.CurrentSession)
                    && g.All(x => x.Row.Pid != me)))
            .Where(t => t.Percent >= 0.5)
            .OrderByDescending(t => t.Percent)
            .Take(take)
            .ToList();
    }
}
