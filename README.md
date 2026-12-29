# Switchover Live

Switchover is an independent Windows x64 app for managing your Codex accounts. It is unaffiliated with OpenAI. Choosing an account affects new sessions launched through the included `switch-codex.exe` companion. Ordinary `codex` commands, running agents, existing terminals and ChatGPT desktop conversations stay unchanged.

## Already using 1.0.2?

Choose **Settings → Quit Switchover** in 1.0.2. Closing the window only hides it. Open [Switchover.exe in the 1.0.3 folder](artifacts/Switchover-Live-1.0.3/Switchover.exe). Keep the entire folder together. This standalone app uses your existing Switchover Live data and doesn't require an installation. The two versions share a single-instance guard, so opening either while the other is running brings the running version to the front.

The installed shortcut still starts 1.0.2. Use the 1.0.3 executable for the new controls. The older version ignores the new backup setting and can discard it when saving preferences. For a permanent replacement, see the reinstall notes below.

## Fresh install

1. Open **[Switchover-Live-1.0.3-Setup.exe](artifacts/Switchover-Live-1.0.3-Setup.exe)**. Windows may warn or block it because it has no Authenticode publisher signature.
2. Install for your Windows user. Keep the default Start menu shortcut **Switchover Live**. A desktop shortcut is optional. The app opens after setup by default.
3. If Codex is already available in a supported location, Switchover checks the native executable against the pinned release. An existing shell shim is never run for discovery. If the app finds an unverified build or no compatible executable, choose **Install Codex**. This downloads and verifies the [official Windows 0.180.0 package](https://github.com/openai/codex/releases/tag/rust-v0.180.0) into private app storage. **Check again** repeats detection. The installer does not bundle Codex.

The app includes .NET 10.0.16. Windows needs .NET Framework 4.8 for setup and the [Microsoft Edge WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/) for the window. End users do not need Node.js, PowerShell 7 or a PATH change. You need internet access for sign-in, usage checks and any private Codex download.

## Connect and switch

- Choose **Connect account** to start a real ChatGPT sign-in. Complete it in your browser. **Copy link** lets you use another browser. Keep the link private. **Cancel** ends the attempt. **Try again** starts another sign-in after a failure.
- Choose **Connect another** to add a second account or **Done** to finish with one. Use **Reconnect** only for the intended profile.
- **Check now** refreshes usage. Unavailable usage is shown separately from zero remaining. **Use this one** selects an eligible account for future companion launches. A known limit on the current account pauses switching. Wait for a reset or contact your workspace administrator.
- **Disconnect…** signs the profile out through Codex after confirmation and keeps local session files. When multiple accounts remain, switch away from the active account before disconnecting it.
- Closing the window hides it in the system tray. Click the tray icon or press **Ctrl+T** in the window for the tray menu. **Settings** offers appearance options and **Quit Switchover**.

## Set a one-time backup after sign-out

**Switch automatically** starts off. With two connected accounts showing available usage, click the switch and choose **Use … as backup**. Cancel leaves it off. To cancel a saved choice, click the switch again.

Switchover checks on startup, on **Check now** and every two minutes while it's running, including in the tray. If Codex explicitly reports that your selected account is signed out, Switchover rechecks that sign-out and the chosen backup. After confirmation, it saves the new selection for future companion sessions, records one switch and turns the rule off. A change of account, adding or reconnecting an account, removing one or switching manually clears the choice.

Network errors, ambiguous responses and usage limits never trigger switching. When a check cannot confirm available usage for both accounts, the rule pauses until both report healthy usage again. Codex can return usage percentages without confirming permission to use them. If the rule stays paused, check both accounts or reconnect as needed. Running sessions stay on their original accounts. Switchover does not migrate sessions or replay prompts. Observe [OpenAI’s terms](https://openai.com/policies/terms-of-use/) and workspace limits.

## Use the selected account

Open **Settings → Copy PowerShell command**. Paste the command in PowerShell from the directory where you want to work. Press Enter for an interactive session. For a batch run, append a space and `exec 'Explain the folder layout'` before pressing Enter.

For a compatible agent, choose **Settings → Copy executable path** and paste it into that client's executable setting. In cmd, surround the path with double quotes. In Git Bash, use the corresponding quoted Unix path. The companion forwards arguments, working directory, terminal streams and exit status. Copy the command again after reinstalling to a different folder.

## Data, repair and removal

Each connected account uses a separate Codex home under `%LOCALAPPDATA%\Switchover.Live\Profiles`. The app and companion share this stable location. Codex manages authentication in [keyring mode](https://developers.openai.com/codex/auth/). Switchover keeps references to your profiles, appearance, the optional backup rule with hashed identity checks and up to 50 switches in `preferences.json`. It does not import existing credentials. Keep the whole data directory private.

Quit Switchover and close companion sessions before repair or removal. Reopen the exact same installer for repair. Remove **Switchover Live** through Windows Settings → Apps → Installed apps. Setup keeps app data by default. Disconnect accounts before removing data if you also want Codex to sign them out. Deleting files alone does not guarantee removal of keyring entries.

This local build has no automatic updates or sign-in startup entries. SetupKit signs the package manifest with a temporary key held in memory for one build. Save the original installer. A new build gets a different trust pin, so uninstall the previous build with data retention before installing a replacement. No update service is published.

## Build

Use Windows x64, PowerShell 7.5 or later, .NET SDK 10.0.405, .NET Framework 4.8 targeting assemblies and vpk 1.2.0 in the default .NET tools location. The build uses the sibling SetupKit checkout at `8aeef2cb82f70af366003f725ca6726e10db7fa0`. Its package source defaults to the local NuGet package cache. Supply `-KitPackages` to override that source. The local `artifacts\local-feed` needs the 10.0.16 win-x64 runtime packs for Microsoft.NETCore.App, Microsoft.WindowsDesktop.App and Microsoft.AspNetCore.App plus Microsoft.Web.WebView2 1.0.4402.50.

```powershell
pwsh -NoProfile -File .\build\Live.ps1
```

The packer publishes from a fresh source copy, checks the self-contained app and companion, and exports the pinned kit to an isolated build folder. Two local guards skip SetupKit's scheduler registration and first-install worker when updates are off. The shared kit checkout stays unchanged. Versioned outputs appear in the artifacts folder. If that version's standalone folder already exists, the packer writes to the fresh build folder instead.

Build, archive and isolated fixture checks do not establish live runtime compatibility. Real sign-in, usage reads, OS notifications, repair and removal require separate verification. See the [app-server protocol](https://developers.openai.com/codex/app-server/) and [pinned credential storage implementation](https://github.com/openai/codex/blob/rust-v0.180.0/codex-rs/login/src/auth/storage.rs) for the integration interfaces.
