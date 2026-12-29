using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Switchover;

internal static class CodexInstall
{
    // Installer tests compile a separate identity so they cannot reach the real app or its data.
#if SWITCHOVER_TEST
    internal const string Identity = "SetupKitTest.SwitchoverUpdate";
#else
    internal const string Identity = "Switchover.Live";
#endif
    // The desktop and console apps share this path across versioned installation folders.
    public static readonly string Root = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Identity);
    private static readonly bool Arm = RuntimeInformation.OSArchitecture == Architecture.Arm64;
    private static readonly string Machine = Arm ? "arm64" : "x64";
    private static readonly string Target = (Arm ? "aarch64" : "x86_64") + "-pc-windows-msvc";
    internal const string Version = "0.180.0";
    private static readonly string Tools = Path.Combine(Root, "Tools", Version);
    private static string Native(string package) => Path.Combine(package, "vendor", Target, "bin", "codex.exe");

    // Pinned digests from https://github.com/openai/codex/releases/tag/rust-v0.180.0
    private static bool Verified(string path)
    {
        try
        {
            if (!File.Exists(path)) return false;
            using var file = File.OpenRead(path);
            if (file.Length != (Arm ? 348007728 : 412357936)) return false;
            return Convert.ToHexStringLower(SHA256.HashData(file)) == (Arm
                ? "f2e2da1d579b6e5793345761d3344b82fabd907974ce3bc8e5764f2c80ea6e8b"
                : "1ced3037c27ab68bd7e53e7ef5801293fea743ec7474b6318d2788c8d0bbf9a2");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>
    /// The Codex program itself, not npm's wrapper: its process id is what Codex writes in its log.
    /// The user's own installation wins over the private copy.
    /// </summary>
    public static string? Locate()
    {
        var folders = (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(folder => folder.Trim('"')).Where(Path.IsPathFullyQualified).ToList();
        folders.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm"));
        var npm = folders.Select(folder => Path.Combine(folder, "node_modules", "@openai"))
            .SelectMany(scope => new[]
            {
                Native(Path.Combine(scope, "codex", "node_modules", "@openai", "codex-win32-" + Machine)),
                Native(Path.Combine(scope, "codex-win32-" + Machine)),
                Native(Path.Combine(scope, "codex"))
            });
        var direct = folders.Where(folder => !IsSwitchoverCommand(folder)).Select(folder => Path.Combine(folder, "codex.exe"))
            .Append(Path.Combine(Vault.UserHome, ".local", "bin", "codex.exe"));
        return npm.Concat(direct).Append(Native(Path.Combine(Tools, "package"))).FirstOrDefault(File.Exists);
    }

    // Our own codex command is on PATH too. Starting it from itself would never end.
    private static bool IsSwitchoverCommand(string folder) =>
        folder.StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase)
        || Path.GetDirectoryName(folder.TrimEnd('\\')) is { } parent && File.Exists(Path.Combine(parent, "setupkit.json"));

    private static string Required() => Locate() ?? throw new IOException("Codex is not installed. Open Switchover to install it.");

    /// <summary>Codex exactly as the user would start it, with their own environment.</summary>
    public static ProcessStartInfo UserStart(IEnumerable<string> arguments)
    {
        var path = Required();
        var info = new ProcessStartInfo(path, arguments) { UseShellExecute = false };
        // This is how npm's wrapper tells Codex which updater to use.
        if (path.Contains(@"\node_modules\", StringComparison.OrdinalIgnoreCase)) info.Environment["CODEX_MANAGED_BY_NPM"] = "1";
        return info;
    }

    public static async Task<string> Download(CancellationToken cancel)
    {
        string staging = Path.Combine(Root, "Tools", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        var archive = Path.Combine(staging, "codex.tgz");
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            var url = $"https://github.com/openai/codex/releases/download/rust-v{Version}/codex-npm-win32-{Machine}-{Version}.tgz";
            using var download = await http.GetStreamAsync(url, cancel);
            await using (var file = File.Create(archive))
            {
                await download.CopyToAsync(file, cancel);
                file.Position = 0;
                string digest = Convert.ToHexStringLower(await SHA256.HashDataAsync(file, cancel));
                if (digest != (Arm
                    ? "5447ce51ce4c8609e9f662850a57fa13b692d265857ff82937a1d46d490068c7"
                    : "a268036769577a16341c3adfa83671ad659d18e955f8293ef803ef8ada7774ed"))
                    throw new InvalidDataException();
                file.Position = 0;
                using var gzip = new GZipStream(file, CompressionMode.Decompress);
                await TarFile.ExtractToDirectoryAsync(gzip, staging, false, cancel);
            }
            var exe = Native(Path.Combine(staging,"package"));
            if (!await Task.Run(() => Verified(exe), cancel)) throw new InvalidDataException();
            cancel.ThrowIfCancellationRequested();
            File.Delete(archive);
            if (Directory.Exists(Tools))
                Directory.Move(Tools, Tools + ".old-" + Guid.NewGuid().ToString("N"));
            Directory.Move(staging, Tools);
            return Native(Path.Combine(Tools,"package"));
        }
        finally
        {
            // Only remove this attempt's own temporary download and extracted files.
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        }
    }

    /// <summary>Codex for a usage check or sign-in, bound to one login folder.</summary>
    public static ProcessStartInfo IsolatedStart(string home)
    {
        var info = new ProcessStartInfo(Required()) { UseShellExecute = false, WorkingDirectory = home };
        foreach (var key in info.Environment.Keys.ToArray())
            if (key.StartsWith("CODEX_", StringComparison.OrdinalIgnoreCase)
                || key.StartsWith("OPENAI_", StringComparison.OrdinalIgnoreCase)
                || key.StartsWith("CHATGPT_", StringComparison.OrdinalIgnoreCase))
                info.Environment.Remove(key);
        info.Environment["CODEX_HOME"] = home;
        info.ArgumentList.Add("-c");
        info.ArgumentList.Add("cli_auth_credentials_store=\"file\"");
        return info;
    }
}
