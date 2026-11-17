using System.Runtime.InteropServices;
using System.Text;

namespace UpsMode.Native;

internal sealed record GpuInfo(
    string Name, double PowerW, int UtilPercent,
    double LimitW, double DefaultLimitW, double MinLimitW, double MaxLimitW);

/// <summary>
/// Видеокарта NVIDIA через nvml.dll (ставится вместе с драйвером; та же библиотека, что у nvidia-smi).
/// Читать можно без прав, менять лимит мощности — только от администратора.
/// </summary>
internal static class Nvml
{
    public const int NoPermission = 4;
    public const int Unavailable = 100;

    private static readonly object Gate = new();
    private static bool _tried, _ok;
    private static IntPtr _device;
    private static string _name = "";

    private static bool Init()
    {
        lock (Gate)
        {
            if (_tried) return _ok;
            _tried = true;
            try
            {
                if (nvmlInit_v2() != 0) return false;
                if (nvmlDeviceGetHandleByIndex_v2(0, out _device) != 0) return false;
                var buf = new byte[96];
                if (nvmlDeviceGetName(_device, buf, (uint)buf.Length) == 0)
                {
                    int end = Array.IndexOf(buf, (byte)0);
                    _name = Encoding.ASCII.GetString(buf, 0, end < 0 ? buf.Length : end);
                }
                _ok = true;
            }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException) { }
            return _ok;
        }
    }

    public static GpuInfo? Read()
    {
        if (!Init()) return null;
        try
        {
            double power = nvmlDeviceGetPowerUsage(_device, out uint mw) == 0 ? mw / 1000.0 : double.NaN;
            int util = nvmlDeviceGetUtilizationRates(_device, out Utilization u) == 0 ? (int)u.Gpu : 0;
            double limit = nvmlDeviceGetPowerManagementLimit(_device, out uint l) == 0 ? l / 1000.0 : double.NaN;
            double def = nvmlDeviceGetPowerManagementDefaultLimit(_device, out uint d) == 0 ? d / 1000.0 : double.NaN;
            double min = double.NaN, max = double.NaN;
            if (nvmlDeviceGetPowerManagementLimitConstraints(_device, out uint lo, out uint hi) == 0)
            {
                min = lo / 1000.0;
                max = hi / 1000.0;
            }
            return new GpuInfo(_name, power, util, limit, def, min, max);
        }
        catch { return null; }
    }

    /// <summary>Возвращает код NVML: 0 — успех, 4 — нет прав.</summary>
    public static int SetLimit(double watts)
    {
        if (!Init()) return Unavailable;
        try { return nvmlDeviceSetPowerManagementLimit(_device, (uint)Math.Round(watts * 1000)); }
        catch { return Unavailable; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Utilization { public uint Gpu; public uint Memory; }

    [DllImport("nvml.dll")] private static extern int nvmlInit_v2();
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetName(IntPtr device, byte[] name, uint length);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetPowerUsage(IntPtr device, out uint milliwatts);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetUtilizationRates(IntPtr device, out Utilization utilization);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetPowerManagementLimit(IntPtr device, out uint milliwatts);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetPowerManagementDefaultLimit(IntPtr device, out uint milliwatts);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetPowerManagementLimitConstraints(IntPtr device, out uint min, out uint max);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceSetPowerManagementLimit(IntPtr device, uint milliwatts);
}
