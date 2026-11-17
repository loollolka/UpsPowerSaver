using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace UpsMode.Native;

/// <summary>Монитор, подключённый к рабочему столу, и его текущий режим.</summary>
internal class DisplayInfo
{
    /// <summary>Имя выхода видеокарты, например \\.\DISPLAY1.</summary>
    public string Device { get; set; } = "";
    /// <summary>Идентификатор самого монитора (модель + разъём) — не меняется между перезагрузками.</summary>
    public string MonitorId { get; set; } = "";
    public string Name { get; set; } = "";
    public bool Primary { get; set; }
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public int Hz { get; set; }
    public int Bpp { get; set; }
    public int Orientation { get; set; }
}

internal readonly record struct Brightness(int Current, int Max)
{
    public int Percent => Max <= 0 ? 0 : (int)Math.Round(Current * 100.0 / Max);
}

/// <summary>
/// Мониторы: частота и отключение — штатным ChangeDisplaySettingsEx (как в «Параметрах» Windows),
/// яркость — по DDC/CI (то же, что кнопки на самом мониторе).
/// </summary>
internal static class Displays
{
    public static List<DisplayInfo> Enumerate()
    {
        var list = new List<DisplayInfo>();
        for (uint i = 0; i < 64; i++)
        {
            var adapter = NewDisplayDevice();
            if (!EnumDisplayDevices(null, i, ref adapter, 0)) break;
            if ((adapter.StateFlags & MirroringDriver) != 0) continue;
            if ((adapter.StateFlags & AttachedToDesktop) == 0) continue;

            var mode = NewDevMode();
            if (!EnumDisplaySettingsEx(adapter.DeviceName, EnumCurrentSettings, ref mode, 0)) continue;

            string monitorId = "", name = "";
            var monitor = NewDisplayDevice();
            if (EnumDisplayDevices(adapter.DeviceName, 0, ref monitor, GetDeviceInterfaceName))
            {
                // \\?\DISPLAY#<модель>#<экземпляр>#{<класс устройства>}
                string[] parts = monitor.DeviceID.Split('#');
                if (parts.Length >= 3)
                {
                    monitorId = parts[1] + "\\" + parts[2];
                    name = EdidName(parts[1], parts[2]) ?? "";
                }
            }
            if (name.Length == 0) name = "Монитор " + (list.Count + 1);

            list.Add(new DisplayInfo
            {
                Device = adapter.DeviceName,
                MonitorId = monitorId,
                Name = name,
                Primary = (adapter.StateFlags & PrimaryDevice) != 0,
                X = mode.dmPositionX,
                Y = mode.dmPositionY,
                Width = mode.dmPelsWidth,
                Height = mode.dmPelsHeight,
                Hz = mode.dmDisplayFrequency,
                Bpp = mode.dmBitsPerPel,
                Orientation = mode.dmDisplayOrientation
            });
        }
        return list;
    }

    /// <summary>Частоты, которые монитор умеет на данном разрешении.</summary>
    public static List<int> RefreshRates(string device, int width, int height, int bpp)
    {
        var rates = new SortedSet<int>();
        for (int i = 0; i < 4096; i++)
        {
            var m = NewDevMode();
            if (!EnumDisplaySettingsEx(device, i, ref m, 0)) break;
            if (m.dmPelsWidth != width || m.dmPelsHeight != height || m.dmBitsPerPel != bpp) continue;
            if ((m.dmDisplayFlags & Interlaced) != 0) continue;
            if (m.dmDisplayFrequency > 1) rates.Add(m.dmDisplayFrequency);
        }
        return [.. rates];
    }

    /// <summary>
    /// Подбирает частоту: самую высокую из доступных, не превышающую запрошенную.
    /// Выше исходной не поднимает никогда.
    /// </summary>
    public static int PickRefresh(IReadOnlyCollection<int> rates, int requested, int original)
    {
        if (rates.Count == 0) return original;
        int cap = Math.Min(requested, original);
        // +1: частоту 59,94 Гц драйверы называют и «59», и «60»
        var fit = rates.Where(r => r <= cap + 1 && r <= original).ToList();
        if (fit.Count > 0) return fit.Max();
        int lowest = rates.Min();
        return lowest < original ? lowest : original;
    }

    /// <summary>Меняет частоту. testOnly — только спросить драйвер, примет ли он такой режим.</summary>
    public static int SetRefresh(string device, int hz, bool testOnly)
    {
        var m = NewDevMode();
        if (!EnumDisplaySettingsEx(device, EnumCurrentSettings, ref m, 0)) return BadParam;
        m.dmDisplayFrequency = hz;
        m.dmFields = FieldWidth | FieldHeight | FieldBpp | FieldFrequency;
        return ChangeDisplaySettingsEx(device, ref m, IntPtr.Zero, testOnly ? Test : UpdateRegistry, IntPtr.Zero);
    }

    /// <summary>Отключает монитор от рабочего стола (он уходит в ждущий режим). Нужен Commit().</summary>
    public static int Detach(string device)
    {
        var m = NewDevMode();
        m.dmFields = FieldPosition | FieldWidth | FieldHeight;   // нулевой размер = «отключить»
        return ChangeDisplaySettingsEx(device, ref m, IntPtr.Zero, UpdateRegistry | NoReset, IntPtr.Zero);
    }

    /// <summary>Подключает монитор обратно в прежнем режиме и на прежнем месте. Нужен Commit().</summary>
    public static int Attach(DisplayInfo d)
    {
        var m = NewDevMode();
        m.dmFields = FieldPosition | FieldWidth | FieldHeight | FieldBpp | FieldFrequency | FieldOrientation;
        m.dmPositionX = d.X;
        m.dmPositionY = d.Y;
        m.dmPelsWidth = d.Width;
        m.dmPelsHeight = d.Height;
        m.dmBitsPerPel = d.Bpp;
        m.dmDisplayFrequency = d.Hz;
        m.dmDisplayOrientation = d.Orientation;
        return ChangeDisplaySettingsEx(d.Device, ref m, IntPtr.Zero, UpdateRegistry | NoReset, IntPtr.Zero);
    }

    /// <summary>Применяет накопленные Detach/Attach разом.</summary>
    public static int Commit() => ChangeDisplaySettingsExNull(null, IntPtr.Zero, IntPtr.Zero, 0, IntPtr.Zero);

    /// <summary>Запасной способ включить все мониторы: то же, что Win+P → «Расширить».</summary>
    public static int ExtendAll() => SetDisplayConfig(0, IntPtr.Zero, 0, IntPtr.Zero, TopologyExtend | SdcApply);

    public static string Explain(int code) => code switch
    {
        0 => "успешно",
        1 => "нужна перезагрузка",
        -1 => "драйвер отказал",
        -2 => "режим не поддерживается",
        -3 => "не удалось сохранить настройку",
        -4 => "неверные флаги",
        -5 => "неверный параметр",
        _ => "ошибка " + code
    };

    // ---------- яркость (DDC/CI) ----------

    /// <summary>Яркость мониторов, которые отвечают по DDC/CI. Ключ — имя выхода (\\.\DISPLAYn).</summary>
    public static Dictionary<string, Brightness> ReadBrightness()
    {
        var result = new Dictionary<string, Brightness>(StringComparer.OrdinalIgnoreCase);
        ForEachPhysical((device, handle) =>
        {
            if (result.ContainsKey(device)) return;
            if (TryGetVcp(handle, VcpBrightness, out uint cur, out uint max) && max > 0)
                result[device] = new Brightness((int)cur, (int)max);
        });
        return result;
    }

    public static bool SetBrightness(string device, int percent)
    {
        bool ok = false;
        ForEachPhysical((dev, handle) =>
        {
            if (ok || !dev.Equals(device, StringComparison.OrdinalIgnoreCase)) return;
            if (!TryGetVcp(handle, VcpBrightness, out _, out uint max) || max == 0) return;
            uint value = (uint)Math.Round(Math.Clamp(percent, 0, 100) * max / 100.0);
            for (int i = 0; i < 3 && !ok; i++)
            {
                ok = SetVCPFeature(handle, VcpBrightness, value);
                Thread.Sleep(60);   // мониторам нужна пауза между командами DDC/CI
            }
        });
        return ok;
    }

    private static bool TryGetVcp(IntPtr handle, byte code, out uint current, out uint max)
    {
        current = max = 0;
        for (int i = 0; i < 3; i++)
        {
            if (GetVCPFeatureAndVCPFeatureReply(handle, code, out _, out current, out max)) return true;
            Thread.Sleep(60);
        }
        return false;
    }

    private static void ForEachPhysical(Action<string, IntPtr> action)
    {
        var monitors = new List<IntPtr>();
        MonitorEnumProc callback = (IntPtr h, IntPtr hdc, ref RECT rc, IntPtr data) => { monitors.Add(h); return true; };
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, callback, IntPtr.Zero);
        GC.KeepAlive(callback);

        foreach (IntPtr hm in monitors)
        {
            var info = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (!GetMonitorInfo(hm, ref info)) continue;
            if (!GetNumberOfPhysicalMonitorsFromHMONITOR(hm, out uint count) || count == 0) continue;
            var physical = new PHYSICAL_MONITOR[count];
            if (!GetPhysicalMonitorsFromHMONITOR(hm, count, physical)) continue;
            try
            {
                foreach (var p in physical) action(info.szDevice, p.hPhysicalMonitor);
            }
            finally { DestroyPhysicalMonitors(count, physical); }
        }
    }

    /// <summary>Название модели из EDID (то, что монитор сам о себе сообщает).</summary>
    private static string? EdidName(string hardwareId, string instance)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(
                $@"SYSTEM\CurrentControlSet\Enum\DISPLAY\{hardwareId}\{instance}\Device Parameters");
            if (key?.GetValue("EDID") is not byte[] edid || edid.Length < 128) return null;
            for (int off = 54; off <= 108; off += 18)
            {
                if (edid[off] != 0 || edid[off + 1] != 0 || edid[off + 2] != 0 || edid[off + 3] != 0xFC) continue;
                string s = Encoding.ASCII.GetString(edid, off + 5, 13);
                int end = s.IndexOf('\n');
                if (end >= 0) s = s[..end];
                s = s.Trim();
                return s.Length > 0 ? s : null;
            }
        }
        catch { }
        return null;
    }

    private static DISPLAY_DEVICE NewDisplayDevice() => new() { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
    private static DEVMODE NewDevMode() => new() { dmSize = (short)Marshal.SizeOf<DEVMODE>() };

    // ---------- WinAPI ----------

    private const int EnumCurrentSettings = -1;
    private const uint GetDeviceInterfaceName = 1;
    private const int AttachedToDesktop = 0x1, PrimaryDevice = 0x4, MirroringDriver = 0x8;
    private const int FieldOrientation = 0x80, FieldPosition = 0x20, FieldBpp = 0x40000,
        FieldWidth = 0x80000, FieldHeight = 0x100000, FieldFrequency = 0x400000;
    private const int Interlaced = 0x2;
    private const uint UpdateRegistry = 0x1, Test = 0x2, NoReset = 0x10000000;
    private const int BadParam = -5;
    private const uint TopologyExtend = 0x4, SdcApply = 0x80;
    private const byte VcpBrightness = 0x10;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAY_DEVICE
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public short dmSpecVersion;
        public short dmDriverVersion;
        public short dmSize;
        public short dmDriverExtra;
        public int dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public int dmDisplayOrientation;
        public int dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public short dmLogPixels;
        public int dmBitsPerPel;
        public int dmPelsWidth;
        public int dmPelsHeight;
        public int dmDisplayFlags;
        public int dmDisplayFrequency;
        public int dmICMMethod;
        public int dmICMIntent;
        public int dmMediaType;
        public int dmDitherType;
        public int dmReserved1;
        public int dmReserved2;
        public int dmPanningWidth;
        public int dmPanningHeight;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PHYSICAL_MONITOR
    {
        public IntPtr hPhysicalMonitor;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szPhysicalMonitorDescription;
    }

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdc, ref RECT rect, IntPtr data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevices(string? device, uint index, ref DISPLAY_DEVICE displayDevice, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettingsEx(string device, int modeNum, ref DEVMODE devMode, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ChangeDisplaySettingsEx(string? device, ref DEVMODE devMode, IntPtr hwnd, uint flags, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "ChangeDisplaySettingsExW")]
    private static extern int ChangeDisplaySettingsExNull(string? device, IntPtr devMode, IntPtr hwnd, uint flags, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern int SetDisplayConfig(uint numPaths, IntPtr paths, uint numModes, IntPtr modes, uint flags);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc callback, IntPtr data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX info);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, out uint count);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, uint count, [Out] PHYSICAL_MONITOR[] monitors);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool DestroyPhysicalMonitors(uint count, [In] PHYSICAL_MONITOR[] monitors);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool GetVCPFeatureAndVCPFeatureReply(IntPtr hMonitor, byte code, out uint type, out uint current, out uint max);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool SetVCPFeature(IntPtr hMonitor, byte code, uint value);
}
