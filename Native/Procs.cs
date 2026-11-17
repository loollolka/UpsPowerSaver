using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace UpsMode.Native;

/// <summary>Процесс из системного снимка. Name — без «.exe». CpuTicks — в единицах по 100 нс.</summary>
internal readonly record struct ProcRow(int Pid, int ParentPid, string Name, int Session, long CpuTicks);

internal sealed record TopItem(string Name, double Percent, int Count, bool Closable);

internal static class Procs
{
    public static readonly int CurrentSession = Process.GetCurrentProcess().SessionId;

    /// <summary>
    /// Все процессы системы с затраченным процессорным временем. В отличие от Process.GetProcesses,
    /// видит и системные службы (Защитник, обновления), которые часто и грузят ПК.
    /// </summary>
    public static List<ProcRow> Snapshot()
    {
        int size = 1 << 20;
        for (int attempt = 0; attempt < 6; attempt++)
        {
            IntPtr buf = Marshal.AllocHGlobal(size);
            try
            {
                int status = NtQuerySystemInformation(SystemProcessInformation, buf, size, out int needed);
                if (status == StatusInfoLengthMismatch)
                {
                    size = Math.Max(size * 2, needed + (1 << 16));
                    continue;
                }
                if (status != 0) return [];

                var list = new List<ProcRow>(512);
                IntPtr p = buf;
                while (true)
                {
                    int next = Marshal.ReadInt32(p, 0x00);
                    long user = Marshal.ReadInt64(p, 0x28);
                    long kernel = Marshal.ReadInt64(p, 0x30);
                    int nameBytes = (ushort)Marshal.ReadInt16(p, 0x38);
                    IntPtr namePtr = Marshal.ReadIntPtr(p, 0x40);
                    int pid = (int)(long)Marshal.ReadIntPtr(p, 0x50);
                    int parent = (int)(long)Marshal.ReadIntPtr(p, 0x58);
                    int session = Marshal.ReadInt32(p, 0x64);

                    string name = namePtr != IntPtr.Zero && nameBytes > 0
                        ? Marshal.PtrToStringUni(namePtr, nameBytes / 2)
                        : pid == 0 ? "Idle" : "System";
                    if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];

                    list.Add(new ProcRow(pid, parent, name, session, user + kernel));
                    if (next == 0) break;
                    p += next;
                }
                return list;
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        return [];
    }

    public static string? GetPath(int pid)
    {
        IntPtr h = OpenProcess(QueryLimited, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            uint size = (uint)sb.Capacity;
            return QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString(0, (int)size) : null;
        }
        finally { CloseHandle(h); }
    }

    /// <summary>Командная строка процесса — чтобы потом запустить программу так же, как она была запущена.</summary>
    public static string? GetCommandLine(int pid)
    {
        IntPtr h = OpenProcess(QueryLimited | VmRead, false, pid);
        if (h == IntPtr.Zero) h = OpenProcess(QueryLimited, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            int size = 4096;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                IntPtr buf = Marshal.AllocHGlobal(size);
                try
                {
                    int status = NtQueryInformationProcess(h, ProcessCommandLineInformation, buf, size, out int needed);
                    if (status == StatusInfoLengthMismatch || status == StatusBufferTooSmall || status == StatusBufferOverflow)
                    {
                        size = Math.Max(size * 2, needed + 64);
                        continue;
                    }
                    if (status != 0) return null;
                    int bytes = (ushort)Marshal.ReadInt16(buf, 0);
                    IntPtr str = Marshal.ReadIntPtr(buf, 8);
                    return str == IntPtr.Zero ? null : Marshal.PtrToStringUni(str, bytes / 2);
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
            return null;
        }
        finally { CloseHandle(h); }
    }

    /// <summary>Аргументы из командной строки (всё, что после пути к exe).</summary>
    public static string ArgsOf(string? commandLine, string exePath)
    {
        if (string.IsNullOrWhiteSpace(commandLine)) return "";
        string cmd = commandLine.Trim();
        if (cmd.StartsWith('"'))
        {
            int end = cmd.IndexOf('"', 1);
            return end < 0 ? "" : cmd[(end + 1)..].Trim();
        }
        if (cmd.StartsWith(exePath, StringComparison.OrdinalIgnoreCase)) return cmd[exePath.Length..].Trim();
        int space = cmd.IndexOf(' ');
        return space < 0 ? "" : cmd[(space + 1)..].Trim();
    }

    /// <summary>Завершает процесс вместе с дочерними. true — процесса больше нет.</summary>
    public static bool Kill(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            p.Kill(true);
            p.WaitForExit(3000);
            return true;
        }
        catch (ArgumentException) { return true; }          // уже завершился
        catch (InvalidOperationException) { return true; }  // завершился, пока мы к нему шли
        catch { return false; }
    }

    public static bool AnyRunning(IEnumerable<string> names)
    {
        var set = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
        return Snapshot().Any(r => r.Session == CurrentSession && set.Contains(r.Name));
    }

    public static bool WaitGone(IEnumerable<string> names, int timeoutMs)
    {
        var list = names.ToList();
        var clock = Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < timeoutMs)
        {
            if (!AnyRunning(list)) return true;
            Thread.Sleep(400);
        }
        return !AnyRunning(list);
    }

    /// <summary>Закрывает программу по имени: сначала вежливо (как крестиком), через 3 секунды — принудительно.</summary>
    public static (int Closed, int Failed) CloseByName(string name)
    {
        int me = Environment.ProcessId, closed = 0, failed = 0;
        var list = new List<Process>();
        foreach (var p in Process.GetProcessesByName(name))
        {
            bool mine;
            try { mine = p.Id != me && p.SessionId == CurrentSession; }
            catch { mine = false; }
            if (mine) list.Add(p); else p.Dispose();
        }

        foreach (var p in list)
        {
            try { if (p.MainWindowHandle != IntPtr.Zero) p.CloseMainWindow(); }
            catch { }
        }

        var clock = Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < 3000 && list.Any(p => !Exited(p))) Thread.Sleep(150);

        foreach (var p in list)
        {
            if (Exited(p)) closed++;
            else
            {
                try { p.Kill(true); closed++; }
                catch { failed++; }
            }
            p.Dispose();
        }
        return (closed, failed);
    }

    private static bool Exited(Process p)
    {
        try { return p.HasExited; }
        catch { return true; }
    }

    /// <summary>Steam сам пишет в реестр номер запущенной игры (0 — ничего не запущено).</summary>
    public static bool SteamGameRunning()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            return key?.GetValue("RunningAppID") is int id && id != 0;
        }
        catch { return false; }
    }

    private const int SystemProcessInformation = 5;
    private const int ProcessCommandLineInformation = 60;
    private const int StatusInfoLengthMismatch = unchecked((int)0xC0000004);
    private const int StatusBufferTooSmall = unchecked((int)0xC0000023);
    private const int StatusBufferOverflow = unchecked((int)0x80000005);
    private const uint QueryLimited = 0x1000, VmRead = 0x0010;

    [DllImport("ntdll.dll")]
    private static extern int NtQuerySystemInformation(int infoClass, IntPtr buffer, int length, out int returnLength);

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(IntPtr process, int infoClass, IntPtr buffer, int length, out int returnLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder name, ref uint size);
}

/// <summary>Кто сейчас больше всех грузит процессор — по разнице между двумя снимками.</summary>
internal sealed class CpuTop
{
    private Dictionary<int, ProcRow> _prev = [];
    private long _prevStamp;

    /// <summary>Системные процессы и оболочка Windows — закрывать их из программы нельзя.</summary>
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
        double elapsed = (stamp - prevStamp) * 1e7 / Stopwatch.Frequency;   // в тех же единицах по 100 нс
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
