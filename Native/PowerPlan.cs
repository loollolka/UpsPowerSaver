using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace UpsMode.Native;

/// <summary>
/// Схемы электропитания Windows через powrprof.dll — то же самое, что делает powercfg,
/// только без консольных окон и разбора текста.
/// </summary>
internal static class PowerPlan
{
    public static readonly Guid Balanced = new("381b4222-f694-41f0-9685-ff5bb260df2e");

    /// <summary>Собственная схема программы: создаётся при включении профиля и удаляется при возврате.</summary>
    public static readonly Guid Ours = new("6f3c1b7e-2a94-4d5e-b8c1-0e5a7d3f9a42");

    public static readonly Guid SubProcessor = new("54533251-82be-4824-96c1-47b60b740d00");
    public static readonly Guid ProcMax = new("bc5038f7-23e0-4960-96da-33abaf5935ec");
    public static readonly Guid ProcMax1 = new("bc5038f7-23e0-4960-96da-33abaf5935ed");
    public static readonly Guid BoostMode = new("be337238-0d82-4146-a960-4f3749d470c7");
    public static readonly Guid Epp = new("36687f9e-e3a5-4dbf-b1dc-15eb381c6863");
    public static readonly Guid Epp1 = new("36687f9e-e3a5-4dbf-b1dc-15eb381c6864");

    public static readonly Guid SubVideo = new("7516b95f-f776-4464-8c53-06167f40cc99");
    public static readonly Guid VideoIdle = new("3c0bc021-c8a8-4e07-a973-6b14cbcb2b7e");

    public static readonly Guid SubSleep = new("238c9fa8-0aad-41ed-83f4-97be242c8f20");
    public static readonly Guid StandbyIdle = new("29f6c1db-86da-48c5-9fdb-f2b67b1f44da");
    public static readonly Guid HibernateIdle = new("9d7815a6-7ee4-497e-8888-515a05f02364");

    private const uint AccessScheme = 16;
    private const uint ErrorAlreadyExists = 183;

    public static Guid GetActive()
    {
        Check(PowerGetActiveScheme(IntPtr.Zero, out IntPtr p), "чтение активной схемы питания");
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

    /// <summary>Создаёт схему программы копией «Сбалансированной», если её ещё нет.</summary>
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
                if (rc != 0 && rc != ErrorAlreadyExists) throw Fail(rc, "создание схемы питания");
            }
            finally { Marshal.FreeHGlobal(dest); }
        }

        Guid ours = Ours;
        byte[] n = Encoding.Unicode.GetBytes(name + "\0");
        byte[] d = Encoding.Unicode.GetBytes(description + "\0");
        PowerWriteFriendlyName(IntPtr.Zero, ref ours, IntPtr.Zero, IntPtr.Zero, n, (uint)n.Length);
        PowerWriteDescription(IntPtr.Zero, ref ours, IntPtr.Zero, IntPtr.Zero, d, (uint)d.Length);
    }

    /// <summary>Записывает значение в схему программы (и для сети, и для батареи).</summary>
    public static void Write(Guid sub, Guid setting, uint value)
    {
        Guid ours = Ours;
        Check(PowerWriteACValueIndex(IntPtr.Zero, ref ours, ref sub, ref setting, value), "запись настройки питания");
        PowerWriteDCValueIndex(IntPtr.Zero, ref ours, ref sub, ref setting, value);
    }

    /// <summary>То же, но молча пропускает настройки, которых на этом ПК нет.</summary>
    public static void TryWrite(Guid sub, Guid setting, uint value)
    {
        Guid ours = Ours;
        PowerWriteACValueIndex(IntPtr.Zero, ref ours, ref sub, ref setting, value);
        PowerWriteDCValueIndex(IntPtr.Zero, ref ours, ref sub, ref setting, value);
    }

    /// <summary>Возвращает в схеме программы значение, как в «Сбалансированной».</summary>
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
        Check(PowerSetActiveScheme(IntPtr.Zero, ref scheme), "переключение схемы питания");

    public static void Delete(Guid scheme) =>
        Check(PowerDeleteScheme(IntPtr.Zero, ref scheme), "удаление схемы питания");

    /// <summary>Режим питания Windows («Лучшая производительность» и т. п.), который накладывается поверх схемы.</summary>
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

    public static bool Hibernate() => SetSuspendState(true, false, false);

    private static void Check(uint rc, string what)
    {
        if (rc != 0) throw Fail(rc, what);
    }

    private static InvalidOperationException Fail(uint rc, string what) =>
        new($"{what}: {new Win32Exception((int)rc).Message} (код {rc})");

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

    [DllImport("powrprof.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool SetSuspendState(
        [MarshalAs(UnmanagedType.U1)] bool hibernate,
        [MarshalAs(UnmanagedType.U1)] bool force,
        [MarshalAs(UnmanagedType.U1)] bool wakeupEventsDisabled);

    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr mem);
}
