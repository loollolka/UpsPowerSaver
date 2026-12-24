using System.Runtime.InteropServices;

namespace UpsMode.Native;

/// <summary>
/// Processor power (the built-in RAPL sensor, which Windows gives as the "Energy Meter" counter)
/// and the total load. Read through the standard performance counters, without drivers.
/// Many PCs do not have that counter: then there are no watts.
/// </summary>
internal sealed class CpuSensors : IDisposable
{
    private IntPtr _query;
    private readonly IntPtr _power;
    private readonly IntPtr _load;
    private readonly bool _hasPower, _hasLoad;

    public CpuSensors()
    {
        try
        {
            if (PdhOpenQuery(null, IntPtr.Zero, out _query) != 0)
            {
                _query = IntPtr.Zero;
                return;
            }
            _hasPower = PdhAddEnglishCounter(_query, @"\Energy Meter(RAPL_Package0_PKG)\Power", IntPtr.Zero, out _power) == 0;
            _hasLoad = PdhAddEnglishCounter(_query, @"\Processor(_Total)\% Processor Time", IntPtr.Zero, out _load) == 0;
            PdhCollectQueryData(_query);
        }
        catch (DllNotFoundException) { _query = IntPtr.Zero; }
    }

    public bool HasPower => _hasPower;

    /// <summary>Watts and percent since the previous call. The first call right after creation gives null.</summary>
    public (double? PowerW, double? LoadPercent) Read()
    {
        if (_query == IntPtr.Zero || PdhCollectQueryData(_query) != 0) return (null, null);
        double? power = _hasPower ? Value(_power) / 1000.0 : null;   // the counter is in milliwatts
        double? load = _hasLoad ? Value(_load) : null;
        return (power, load);
    }

    private static double? Value(IntPtr counter) =>
        PdhGetFormattedCounterValue(counter, FormatDouble, out _, out CounterValue v) == 0 && v.Status <= 1
            ? v.Double
            : null;

    public void Dispose()
    {
        if (_query == IntPtr.Zero) return;
        PdhCloseQuery(_query);
        _query = IntPtr.Zero;
    }

    private const uint FormatDouble = 0x200;

    [StructLayout(LayoutKind.Explicit)]
    private struct CounterValue
    {
        [FieldOffset(0)] public uint Status;
        [FieldOffset(8)] public double Double;
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhOpenQuery(string? dataSource, IntPtr userData, out IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhAddEnglishCounter(IntPtr query, string path, IntPtr userData, out IntPtr counter);

    [DllImport("pdh.dll")] private static extern uint PdhCollectQueryData(IntPtr query);
    [DllImport("pdh.dll")] private static extern uint PdhGetFormattedCounterValue(IntPtr counter, uint format, out uint type, out CounterValue value);
    [DllImport("pdh.dll")] private static extern uint PdhCloseQuery(IntPtr query);
}
