# Switchover

Switchover is a Windows app for people who use more than one Codex account of their own. Use `codex` as usual: when one account hits its usage limit, Switchover signs in with the next one and continues the same session. It also covers the ChatGPT desktop app.

**OpenAI's [terms](https://openai.com/policies/terms-of-use/) do not allow getting around usage limits. Rotating accounts can lead to suspension.**

It is an independent project and is not affiliated with OpenAI.

## Download

**[Download Setup.exe](https://github.com/dahbimoad/Switchover/releases/latest/download/Setup.exe)** for 64-bit Windows, or see [all releases](https://github.com/dahbimoad/Switchover/releases).

The installer has no paid publisher certificate, so Windows may show an "unknown publisher" warning. It installs for your Windows user only and needs no administrator rights. Windows needs the [WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/), which most PCs already have.

## Get started

1. Choose **Connect account** and sign in with your browser. **Copy link** lets you use another browser. Keep that link private.
2. Connect at least one more account.
3. Reopen your terminals and agents once, so they find the new `codex` command.

**Switch automatically** is on by default. Turn it off in the window to stop at the limit instead. **Use this one** switches by hand for new sessions. What is already open keeps its account until you restart it.

If Codex is missing, Switchover offers to download the official Windows version 0.180.0 into its own folder and verifies it first.

## When a limit is reached

- **Terminals:** the same session resumes on the next account with its history. `codex exec` works too, including `--json` and `-o`. Switch notices go to stderr. Commands without a session to resume pass straight through.
- **ChatGPT app:** Switchover closes the app, reopens it on the next account and queues a message to continue each limited thread. After four seconds it forces the app to close, which can interrupt other work in it. This needs Switchover open or in the tray. If the app hit its limit while Switchover was closed, Switchover moves it at the next start and reopens those chats without sending anything. After a switch by hand or in a terminal, the window offers **Restart ChatGPT**.
- **Every account empty:** it waits for the first reset, then continues.

The installer puts its `codex` command first on your user PATH and can start Switchover with Windows. An alias, a machine-wide PATH entry or a full path to `codex.exe` can bypass it.

## Updates

Switchover checks GitHub for a new version when it starts and once a day. When one is available, the Settings button says **Update available**. Open it and choose **Update**, then the app downloads, closes and reopens in the new version. You can also choose **Check for updates** at any time.

Every update must carry the same signature as the version you installed. If a new version fails to start, the previous one comes back. Close open Codex sessions before updating.

Versions 1.0.2 and 1.0.3 cannot update themselves. Uninstall them once from **Windows Settings → Apps → Installed apps**, keep your data, and install the current version.

Versions before 1.1.0 kept separate sign-ins. Connect any account that does not appear in the new version again.

## Your data

Sign-ins, the on/off setting and the switch history are stored in `%USERPROFILE%\.codex-accounts`, which only your Windows user and the system can read. The sign-in files are not encrypted, like Codex's own `auth.json`. The Codex Accounts command-line tool uses the same folder. Your current Codex sign-in is added to it automatically. The theme is stored in `%LOCALAPPDATA%\Switchover.Live`.

There is no telemetry. Switchover contacts GitHub for updates and the Codex download. Codex contacts OpenAI for sign-in and usage.

Closing the window keeps Switchover in the system tray. Use **Settings → Quit Switchover** to exit. Uninstalling removes the `codex` command from PATH. It never deletes `.codex-accounts`, so delete that folder yourself if you want the saved sign-ins gone.

## Build

You need 64-bit Windows, PowerShell 7.5, the .NET 10 SDK, the .NET Framework 4.8 targeting pack, `vpk` 1.2.0 and a [SetupKit](https://github.com/dahbimoad/SetupKit) checkout beside this folder at the commit pinned in `build/Live.ps1`. The script restores packages from `artifacts\local-feed`.

```powershell
# Release build, signed with the publisher key
pwsh -NoProfile -File .\build\Live.ps1

# Two versions with a separate identity, for testing an update locally
pwsh -NoProfile -Command ".\build\Live.ps1 -TestVersions 1.1.0,1.1.1"
```

## License

[MIT](LICENSE)
