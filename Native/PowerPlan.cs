using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace UpsMode.Native;

/// <summary>
/// Windows power plans through powrprof.dll: the same as powercfg does,
/// but without console windows and without reading its text.
/// </summary>
internal static partial class PowerPlan
{
    private const uint AccessScheme = 16;
    private const uint ErrorAlreadyExists = 183;

    public static Guid GetActive()
    {
        Check(PowerGetActiveScheme(IntPtr.Zero, out IntPtr p), Loc.T("чтение активной схемы питания", "reading the active power plan"));
        try { return Marshal.PtrToStructure<Guid>(p); }
        finally { LocalFree(p); }
    }

    public static List<Guid> All()
    {
        var list = new List<Guid>();
        for (uint i = 0; i < 256; i++)
        {
            Guid g = Guid.Empty;
            uint size = 16;
            if (PowerEnumerate(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, AccessScheme, i, ref g, ref size) != 0) break;
            list.Add(g);
        }
        return list;
    }

    public static bool Exists(Guid scheme) => All().Contains(scheme);

    public static string Name(Guid scheme)
    {
        uint size = 0;
        PowerReadFriendlyName(IntPtr.Zero, ref scheme, IntPtr.Zero, IntPtr.Zero, null, ref size);
        if (size == 0) return scheme.ToString();
        var buf = new byte[size];
        if (PowerReadFriendlyName(IntPtr.Zero, ref scheme, IntPtr.Zero, IntPtr.Zero, buf, ref size) != 0) return scheme.ToString();
        return Encoding.Unicode.GetString(buf, 0, (int)size).TrimEnd('\0');
    }

    /// <summary>Creates the plan of this program as a copy of Balanced, unless it is already there.</summary>
    public static void EnsureOurs(string name, string description)
    {
        var all = All();
        if (!all.Contains(Ours))
        {
            Guid source = all.Contains(Balanced) ? Balanced : GetActive();
            IntPtr dest = Marshal.AllocHGlobal(16);
            try
            {
                Marshal.StructureToPtr(Ours, dest, false);
                IntPtr destRef = dest;
                uint rc = PowerDuplicateScheme(IntPtr.Zero, ref source, ref destRef);
                if (rc != 0 && rc != ErrorAlreadyExists) throw Fail(rc, Loc.T("создание схемы питания", "creating the power plan"));
            }
            finally { Marshal.FreeHGlobal(dest); }
        }

        Guid ours = Ours;
        byte[] n = Encoding.Unicode.GetBytes(name + "\0");
        byte[] d = Encoding.Unicode.GetBytes(description + "\0");
        PowerWriteFriendlyName(IntPtr.Zero, ref ours, IntPtr.Zero, IntPtr.Zero, n, (uint)n.Length);
        PowerWriteDescription(IntPtr.Zero, ref ours, IntPtr.Zero, IntPtr.Zero, d, (uint)d.Length);
    }

    /// <summary>Writes a value to the plan of this program (both for mains power and for battery).</summary>
    public static void Write(Guid sub, Guid setting, uint value)
    {
        Guid ours = Ours;
        Check(PowerWriteACValueIndex(IntPtr.Zero, ref ours, ref sub, ref setting, value), Loc.T("запись настройки питания", "writing a power setting"));
        PowerWriteDCValueIndex(IntPtr.Zero, ref ours, ref sub, ref setting, value);
    }

    /// <summary>The same, but silently skips settings that this PC does not have.</summary>
    public static void TryWrite(Guid sub, Guid setting, uint value)
    {
        Guid ours = Ours;
        PowerWriteACValueIndex(IntPtr.Zero, ref ours, ref sub, ref setting, value);
        PowerWriteDCValueIndex(IntPtr.Zero, ref ours, ref sub, ref setting, value);
    }

    /// <summary>Puts the value from Balanced back into the plan of this program.</summary>
    public static void CopyFromBalanced(Guid sub, Guid setting)
    {
        Guid ours = Ours, src = Balanced;
        if (PowerReadACValueIndex(IntPtr.Zero, ref src, ref sub, ref setting, out uint ac) == 0)
            PowerWriteACValueIndex(IntPtr.Zero, ref ours, ref sub, ref setting, ac);
        if (PowerReadDCValueIndex(IntPtr.Zero, ref src, ref sub, ref setting, out uint dc) == 0)
            PowerWriteDCValueIndex(IntPtr.Zero, ref ours, ref sub, ref setting, dc);
    }

    public static uint? ReadAc(Guid scheme, Guid sub, Guid setting) =>
        PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, out uint v) == 0 ? v : null;

    public static void SetActive(Guid scheme) =>
        Check(PowerSetActiveScheme(IntPtr.Zero, ref scheme), Loc.T("переключение схемы питания", "switching the power plan"));

    public static void Delete(Guid scheme) =>
        Check(PowerDeleteScheme(IntPtr.Zero, ref scheme), Loc.T("удаление схемы питания", "deleting the power plan"));

    /// <summary>The Windows power mode ("Best performance" and so on), which lies on top of the plan.</summary>
    public static Guid GetOverlay()
    {
        try { return PowerGetActualOverlayScheme(out Guid g) == 0 ? g : Guid.Empty; }
        catch (EntryPointNotFoundException) { return Guid.Empty; }
    }

    public static void SetOverlay(Guid overlay)
    {
        try { PowerSetActiveOverlayScheme(overlay); }
        catch (EntryPointNotFoundException) { }
    }

    public static bool CanHibernate
    {
        get { try { return IsPwrHibernateAllowed(); } catch { return false; } }
    }

    private static void Check(uint rc, string what)
    {
        if (rc != 0) throw Fail(rc, what);
    }

    private static InvalidOperationException Fail(uint rc, string what) =>
        new($"{what}: {new Win32Exception((int)rc).Message} ({Loc.T("код", "code")} {rc})");

    [DllImport("powrprof.dll")] private static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr guidPtr);
    [DllImport("powrprof.dll")] private static extern uint PowerSetActiveScheme(IntPtr root, ref Guid scheme);
    [DllImport("powrprof.dll")] private static extern uint PowerDuplicateScheme(IntPtr root, ref Guid source, ref IntPtr destination);
    [DllImport("powrprof.dll")] private static extern uint PowerDeleteScheme(IntPtr root, ref Guid scheme);
    [DllImport("powrprof.dll")] private static extern uint PowerWriteACValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, uint value);
    [DllImport("powrprof.dll")] private static extern uint PowerWriteDCValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, uint value);
    [DllImport("powrprof.dll")] private static extern uint PowerReadACValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, out uint value);
    [DllImport("powrprof.dll")] private static extern uint PowerReadDCValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, out uint value);
    [DllImport("powrprof.dll")] private static extern uint PowerEnumerate(IntPtr root, IntPtr scheme, IntPtr sub, uint access, uint index, ref Guid buffer, ref uint size);
    [DllImport("powrprof.dll")] private static extern uint PowerReadFriendlyName(IntPtr root, ref Guid scheme, IntPtr sub, IntPtr setting, byte[]? buffer, ref uint size);
    [DllImport("powrprof.dll")] private static extern uint PowerWriteFriendlyName(IntPtr root, ref Guid scheme, IntPtr sub, IntPtr setting, byte[] buffer, uint size);
    [DllImport("powrprof.dll")] private static extern uint PowerWriteDescription(IntPtr root, ref Guid scheme, IntPtr sub, IntPtr setting, byte[] buffer, uint size);
    [DllImport("powrprof.dll")] private static extern uint PowerGetActualOverlayScheme(out Guid overlay);
    [DllImport("powrprof.dll")] private static extern uint PowerSetActiveOverlayScheme(Guid overlay);

    [DllImport("powrprof.dll")]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool IsPwrHibernateAllowed();

    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr mem);
}
