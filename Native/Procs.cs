using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace UpsMode.Native;

internal static partial class Procs
{
    public static readonly int CurrentSession = Process.GetCurrentProcess().SessionId;

    /// <summary>
    /// All processes with the processor time they have used. Unlike Process.GetProcesses it also sees
    /// the system services (Defender, updates), which are often the ones that load the PC.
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

    /// <summary>The command line of a process, to start the program later the same way it was started.</summary>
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

    public static void Start(string exe, string args)
    {
        using var _ = Process.Start(new ProcessStartInfo(exe, args)
        {
            UseShellExecute = true,
            WorkingDirectory = Path.GetDirectoryName(exe) ?? ""
        });
    }

    /// <summary>Ends the process together with its children. true: the process is gone.</summary>
    public static bool Kill(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            p.Kill(true);
            p.WaitForExit(3000);
            return true;
        }
        catch (ArgumentException) { return true; }          // already ended
        catch (InvalidOperationException) { return true; }  // ended while we were on the way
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

    /// <summary>Steam itself writes the number of the running game to the registry (0: nothing is running).</summary>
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
