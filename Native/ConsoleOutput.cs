using System.Runtime.InteropServices;
using System.Text;

namespace UpsMode.Native;

/// <summary>
/// This is a window program, so Windows gives it no console. The text goes to the console the program was started
/// from, or to a file or another program when the output is redirected.
/// </summary>
internal static class ConsoleOutput
{
    public static TextWriter Open()
    {
        bool redirected = GetFileType(GetStdHandle(StdOutput)) is FileTypeDisk or FileTypePipe;
        if (!redirected && AttachConsole(ParentProcess) && !Console.IsOutputRedirected)
        {
            // Unicode: Russian letters and arrows look right with any code page, and the code page itself is not changed.
            Console.OutputEncoding = Encoding.Unicode;
            Console.Out.WriteLine();   // the console has already printed its next prompt, start below it
            return Console.Out;
        }
        return new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
    }

    private const int StdOutput = -11, ParentProcess = -1;
    private const uint FileTypeDisk = 1, FileTypePipe = 3;

    [DllImport("kernel32.dll")] private static extern IntPtr GetStdHandle(int handle);
    [DllImport("kernel32.dll")] private static extern uint GetFileType(IntPtr file);
    [DllImport("kernel32.dll")] private static extern bool AttachConsole(int processId);
}
