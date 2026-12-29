// Stands in for the codex command: same arguments, input, output and exit code.
using Switchover;

try
{
    var arguments = new CodexArgs(args);
    var supervisor = new Supervisor();
    bool switching = Switching.Enabled;
    return switching && arguments.IsResumable
        ? await supervisor.Supervise(args)
        : await supervisor.RunPlain(args, chooseAccount: switching && !arguments.ChangesLogin);
}
catch (Exception e)
{
    Console.Error.WriteLine($"codex (automatic switching): {e.Message}");
    return 1;
}
