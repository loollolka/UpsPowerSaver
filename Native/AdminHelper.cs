using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;

namespace UpsMode.Native;

/// <summary>
/// The program itself runs without administrator rights. For the one thing that needs them it starts
/// itself once more with this single command, and Windows shows its usual prompt.
/// </summary>
internal static class AdminHelper
{
    /// <summary>The program already has administrator rights: no prompt will appear.</summary>
    public static bool AlreadyAdmin => Environment.IsPrivilegedProcess;

    public static void SetGpuLimit(double watts)
    {
        var psi = new ProcessStartInfo(Environment.ProcessPath!, "--set-gpu-limit " + watts.ToString("0", CultureInfo.InvariantCulture))
        {
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden
        };
        try
        {
            using var helper = Process.Start(psi)
                ?? throw new InvalidOperationException(Loc.T("не удалось запустить помощника", "the helper could not be started"));
            if (!helper.WaitForExit(30000))
                throw new InvalidOperationException(Loc.T("помощник не ответил", "the helper did not answer"));
            if (helper.ExitCode != 0)
                throw new InvalidOperationException(Loc.T("драйвер вернул ошибку ", "the driver returned error ") + helper.ExitCode);
        }
        catch (Win32Exception e) when (e.NativeErrorCode == 1223)
        {
            throw new InvalidOperationException(Loc.T("вы отказали в запросе прав администратора", "you declined the administrator prompt"));
        }
    }
}
