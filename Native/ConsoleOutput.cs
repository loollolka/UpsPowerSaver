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
        IntPtr given = GetStdHandle(StdOutput);
        if (GetFileType(given) is not (FileTypeDisk or FileTypePipe) && AttachConsole(ParentProcess))
        {
            if (given == IntPtr.Zero || given == -1 || GetConsoleMode(given, out _))
            {
                // Unicode: Russian letters and arrows look right with any code page, and the code page itself is not changed.
                Console.OutputEncoding = Encoding.Unicode;
                Console.Out.WriteLine();   // the console has already printed its next prompt, start below it
                return Console.Out;
            }
            SetStdHandle(StdOutput, given);   // "> nul": AttachConsole has put the console in its place
        }
        return new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
    }

    private const int StdOutput = -11, ParentProcess = -1;
    private const uint FileTypeDisk = 1, FileTypePipe = 3;

    [DllImport("kernel32.dll")] private static extern IntPtr GetStdHandle(int handle);
    [DllImport("kernel32.dll")] private static extern bool SetStdHandle(int handle, IntPtr value);
    [DllImport("kernel32.dll")] private static extern uint GetFileType(IntPtr file);
    [DllImport("kernel32.dll")] private static extern bool GetConsoleMode(IntPtr console, out uint mode);
    [DllImport("kernel32.dll")] private static extern bool AttachConsole(int processId);
}
