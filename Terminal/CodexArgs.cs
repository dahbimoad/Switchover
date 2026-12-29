namespace Switchover;

/// <summary>Works out how to restart a Codex command line as "resume the same session and carry on".</summary>
internal sealed class CodexArgs
{
    private static readonly HashSet<string> ValueFlags = ["-c", "--config", "--enable", "--disable", "-i", "--image", "-m", "--model",
        "--local-provider", "-p", "--profile", "-s", "--sandbox", "-C", "--cd", "--add-dir", "-a",
        "--ask-for-approval", "--remote", "--remote-auth-token-env", "--env", "-o", "--output-last-message",
        "--output-schema", "--color", "--web-search", "--approvals-reviewer", "--service-tier",
        "--reasoning-summary", "--verbosity", "--effort", "--thread-source", "--cyber-access-program"];
    // Already part of the session, or only meaningful when choosing one.
    private static readonly HashSet<string> NotRepeated = ["-i", "--image", "--last", "--all", "--no-daemon", "--include-non-interactive", "--worktree"];
    // Codex does its work elsewhere, saves no session to resume, or only prints something.
    private static readonly HashSet<string> NotResumable = ["-h", "--help", "-V", "--version", "--remote", "--cloud", "--oss", "--ephemeral"];
    private static readonly HashSet<string> OtherCommands = ["agents", "review", "login", "logout", "mcp", "plugin", "app-server", "remote-control",
        "app", "completion", "update", "doctor", "sandbox", "debug", "queue", "archive", "delete", "migrate-rollouts",
        "migrate-nfs-db", "unarchive", "cloud", "exec-server", "features", "help", "mcp-server", "apply", "a"];

    private readonly string[] arguments;
    private readonly List<string> flags = [];
    private readonly int commandIndex = -1, colorIndex = -1;

    public CodexArgs(string[] arguments)
    {
        this.arguments = arguments;
        for (int i = 0; i < arguments.Length; i++)
        {
            var argument = arguments[i];
            if (!argument.StartsWith('-') || argument == "-")
            {
                if (commandIndex < 0) commandIndex = i;
                continue;
            }
            if (argument == "--") break;
            if (argument == "--color" || argument.StartsWith("--color=")) colorIndex = i;
            int start = i;
            if (ValueFlags.Contains(argument) && i + 1 < arguments.Length) i++;
            if (!NotRepeated.Contains(argument)) flags.AddRange(arguments[start..(i + 1)]);
        }
    }

    private string? Command => commandIndex < 0 ? null : arguments[commandIndex];
    public bool IsExec => Command is "exec" or "e";
    public bool IsJson => flags.Contains("--json") || flags.Contains("--experimental-json");
    /// <summary>These sign in or out themselves, so the login must not be changed under them.</summary>
    public bool ChangesLogin => arguments is ["login" or "logout", ..];

    /// <summary>Whether this command line runs a session that can be resumed on another account.</summary>
    public bool IsResumable => !(Command is { } command && OtherCommands.Contains(command))
        && !flags.Any(flag => NotResumable.Contains(flag.Split('=')[0]));

    // --no-daemon: a shared background server would keep the old login in memory.
    public string[] FirstLaunch => IsExec || arguments.Contains("--no-daemon") ? arguments : ["--no-daemon", .. arguments];

    public string[] Resume(string session) =>
        [IsExec ? "exec" : "--no-daemon", .. flags, "resume", session, Switching.ContinuePrompt];

    /// <summary>Codex turns colours off when its messages pass through us, so ask for them.</summary>
    public string[] WithColor()
    {
        if (colorIndex < 0) return [.. arguments[..(commandIndex + 1)], "--color", "always", .. arguments[(commandIndex + 1)..]];
        var result = (string[])arguments.Clone();
        if (result[colorIndex] == "--color=auto") result[colorIndex] = "--color=always";
        else if (result[colorIndex] == "--color" && result.ElementAtOrDefault(colorIndex + 1) == "auto") result[colorIndex + 1] = "always";
        return result;
    }
}
