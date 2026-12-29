using System.Runtime.InteropServices;

namespace Switchover;

/// <summary>Console settings from before Codex started, put back after its screen had to be closed.</summary>
internal sealed class TerminalState
{
    private const int Input = -10, Output = -11;
    private const string LeaveFullScreen = "\x1b[?1049l\x1b[?2004l\x1b[?1004l\x1b[?1000l\x1b[?1006l\x1b[<u\x1b[?25h\x1b[0m\r\n";
    private readonly uint? input = Mode(Input), output = Mode(Output);

    public void Restore()
    {
        if (output is { } outputMode)
        {
            Console.Out.Write(LeaveFullScreen);
            Console.Out.Flush();
            SetConsoleMode(GetStdHandle(Output), outputMode);
        }
        if (input is { } inputMode) SetConsoleMode(GetStdHandle(Input), inputMode);
    }

    private static uint? Mode(int stream) => GetConsoleMode(GetStdHandle(stream), out uint mode) ? mode : null;

    [DllImport("kernel32.dll")] private static extern IntPtr GetStdHandle(int stream);
    [DllImport("kernel32.dll")] private static extern bool GetConsoleMode(IntPtr handle, out uint mode);
    [DllImport("kernel32.dll")] private static extern bool SetConsoleMode(IntPtr handle, uint mode);
}
