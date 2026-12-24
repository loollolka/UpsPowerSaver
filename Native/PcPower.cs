using System.Diagnostics;

namespace UpsMode.Native;

/// <summary>Turning the PC off with the standard shutdown.exe. The window asks for confirmation first.</summary>
internal static class PcPower
{
    public static void Hibernate() => Run("/h");

    public static void ShutDown() => Run("/s /t 0");

    private static void Run(string args)
    {
        // With the full path: a file with this name next to the program must not be started instead
        string shutdown = Path.Combine(Environment.SystemDirectory, "shutdown.exe");
        using var _ = Process.Start(new ProcessStartInfo(shutdown, args) { UseShellExecute = false, CreateNoWindow = true });
    }
}
