using Switchover;
using System.Diagnostics;

try
{
    if (args is ["--switchover-help"])
    {
        Console.WriteLine("switch-codex [Codex arguments]\nStarts a new session using the selection saved in Switchover. Keep the app running for one-time backup checks after sign-out. Usage limits do not trigger switching. Existing sessions are unchanged.");
        return 0;
    }
    var state = Preferences.Read();
    if (state.Profiles.Count == 0 || !state.Finished)
    {
        Console.Error.WriteLine("Open Switchover and finish connecting your accounts first.");
        return 2;
    }
    var path = CodexInstall.Locate();
    if (path is null)
    {
        Console.Error.WriteLine("Open Switchover to install a verified Codex CLI.");
        return 2;
    }
    var start = CodexInstall.StartInfo(path, state.Profiles[0]);
    foreach (var argument in args) start.ArgumentList.Add(argument);
    // The console sends Ctrl+C to both processes. Let Codex handle it once.
    Console.CancelKeyPress += (_, e) => e.Cancel = true;
    using var child = Process.Start(start) ?? throw new IOException();
    child.WaitForExit();
    return child.ExitCode;
}
catch (Exception)
{
    Console.Error.WriteLine("Could not launch the selected profile. Open Switchover and refresh your accounts.");
    return 1;
}
