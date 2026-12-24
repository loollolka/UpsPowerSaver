using Microsoft.Win32;

namespace UpsMode.Native;

/// <summary>
/// "Open when I sign in to Windows", only for this Windows user, no administrator rights needed.
/// It is on only while a profile is on, to remind the person to restore everything.
/// </summary>
internal static class Autostart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "UpsMode";

    public static void Set(bool on)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (on) key.SetValue(RunValue, $"\"{Environment.ProcessPath}\" --resume");
            else key.DeleteValue(RunValue, false);
        }
        catch { }
    }
}
