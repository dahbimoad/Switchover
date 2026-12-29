# Switchover

Switchover is a Windows app for people who use more than one Codex account of their own. It shows the usage of each account and lets you choose which one new Codex sessions use.

It is an independent project and is not affiliated with OpenAI.

## Download

**[Download Setup.exe](https://github.com/dahbimoad/Switchover/releases/latest/download/Setup.exe)** for 64-bit Windows, or see [all releases](https://github.com/dahbimoad/Switchover/releases).

The installer has no paid publisher certificate, so Windows may show an "unknown publisher" warning. It installs for your Windows user only and needs no administrator rights. Windows needs the [WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/), which most PCs already have.

## Get started

1. Choose **Connect account** and sign in with your browser. **Copy link** lets you use another browser. Keep that link private.
2. Choose **Connect another** to add a second account, or **Done**.
3. Choose **Use this one** to select the account for new sessions.
4. Open **Settings → Copy PowerShell command** and paste it in PowerShell in your project folder.

If Codex is missing, Switchover offers to download the official Windows version 0.180.0 into its own folder and verifies it first. It does not change any Codex you already have.

The copied command starts `switch-codex.exe`, which passes everything you type after it to Codex. **Copy the command again after an update**, because each version has its own folder.

## What it does not do

- It does not change sessions that are already running, plain `codex` commands or the ChatGPT app.
- **It never switches accounts because of a usage limit.** When the selected account reaches a limit, switching pauses until it resets. Follow [OpenAI's terms](https://openai.com/policies/terms-of-use/) and your workspace's rules.

**Switch automatically** covers one case: your selected account gets signed out. You choose a backup account, Switchover confirms the sign-out, selects the backup once and turns the option off.

## Updates

Switchover checks GitHub for a new version when it starts and once a day. When one is available, the Settings button says **Update available**. Open it and choose **Update**, then the app downloads, closes and reopens in the new version. You can also choose **Check for updates** at any time.

Every update must carry the same signature as the version you installed. If a new version fails to start, the previous one comes back. Close any open `switch-codex` sessions before updating.

Versions 1.0.2 and 1.0.3 cannot update themselves. Uninstall them once from **Windows Settings → Apps → Installed apps**, keep your data, and install the current version. Your accounts stay connected.

## Your data

Accounts, settings and the last 50 switches are stored in `%LOCALAPPDATA%\Switchover.Live`. Codex keeps the sign-in details in the Windows credential store. Switchover does not import existing sign-ins and has no telemetry. It contacts GitHub for updates and the Codex download. Codex contacts OpenAI for sign-in and usage.

Closing the window keeps Switchover in the system tray. Use **Settings → Quit Switchover** to exit. Uninstalling keeps your data unless you choose to delete it. Disconnect your accounts first if you also want them signed out.

## Build

You need 64-bit Windows, PowerShell 7.5, the .NET 10 SDK, the .NET Framework 4.8 targeting pack, `vpk` 1.2.0 and a [SetupKit](https://github.com/dahbimoad/SetupKit) checkout beside this folder at the commit pinned in `build/Live.ps1`. The script restores packages from `artifacts\local-feed`.

```powershell
# Release build, signed with the publisher key
pwsh -NoProfile -File .\build\Live.ps1

# Two versions with a separate identity, for testing an update locally
pwsh -NoProfile -Command ".\build\Live.ps1 -TestVersions 1.0.5,1.0.6"
```

## License

[MIT](LICENSE)
