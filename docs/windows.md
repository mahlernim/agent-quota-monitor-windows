# Agent Quota Monitor for Windows

Monitor your AI coding quotas from the Windows tray, main window, or compact floating monitor. This guide ships with the portable ZIP. The [project page](https://github.com/mahlernim/agent-quota-monitor-windows#readme) has screenshots and the latest version of this guide.

## Install and launch

Requires Windows 10 or 11 on x64 and an eligible account with each provider you enable.

Use the [Windows installer](https://github.com/mahlernim/agent-quota-monitor-windows/releases/download/v0.5.6/agent-quota-monitor-windows-0.5.6-setup-win-x64.exe) for a Start menu shortcut and an optional desktop shortcut. Installation is per user and needs no administrator rights.

For the [portable ZIP](https://github.com/mahlernim/agent-quota-monitor-windows/releases/download/v0.5.6/agent-quota-monitor-windows-0.5.6-win-x64.zip), extract the entire archive into a permanent folder and run `agent-quota-monitor-windows.exe`. Keep the `backend` folder and all runtime files beside the executable. Python and .NET runtimes are included.

The installer and application are unsigned. Windows may display an unknown-publisher warning.

## Connect your providers

Open **Settings** (the gear icon) and select only the providers you use. Changes save right away. Existing official sessions are normally discovered within a minute. A first reading may take longer if the provider is unavailable or a cooldown is active. A browser sign-in alone may not be enough.

- **Codex and Claude.** **Sign in** launches the official client's sign-in. If a client is missing, **Install Codex** or **Install Claude Code** shows the official install command and runs it in a visible PowerShell window after you confirm. The clients manage their own authentication and session renewal. If a session lapses, follow the account banner to sign in or open the official client. Claude's **Sign in** works without sending a message.
- **Claude specifically.** The monitor reads the sign-in saved by Claude Code, the command-line tool. The Claude desktop app or claude.ai alone isn't enough. Claude Code needs a Pro, Max, Team, or Enterprise plan. **Sign in** opens a Claude Code window next to the browser. If the browser shows a code instead of returning, paste it into that window.
- **Antigravity.** Install the official CLI and sign in with your personal Google subscription. AQM reads the built-in quota panel in a background terminal. [Google’s installation guide](https://antigravity.google/docs/cli/install)
- **Copilot.** Needs a one-time setup. **Set up Copilot** lists its steps, then installs any missing official tools with winget and the Copilot SDK in a visible window. **Connect** then links the account the GitHub CLI is signed in to. **Sign in** changes the account. See the [Copilot setup guide](https://github.com/mahlernim/agent-quota-monitor-windows/blob/main/docs/copilot-setup.md).

### Claude quota reads

With Claude Code 2.1.281 or a newer 2.x version, the monitor uses its built-in `/usage` command. Claude Code handles authentication and renewal during the read, with no model message. Settings shows **Claude Code CLI (session managed by CLI)**. This source supplies the session and all-model weekly windows, but not model-specific windows.

The default Claude Code subscription login is used. Environment variables for API keys, alternate endpoints, and custom configuration directories do not redirect the monitor's reads. Your environment and client settings stay unchanged.

The monitor chooses the newest supported client in known installation locations. Settings shows its version and source. An outdated client offers **Review CLI updates**. The shared controls check for a newer release and show the official update command before confirmation. The monitor detects the updated client while running and switches readers automatically.

Older clients or failed version checks retain the saved-session reader. Settings explains the fallback and shows the session expiry. Failed version probes retry after five minutes. Update an outdated client before repeating sign-in. If the official client itself needs a login, choose **Sign in**. No message or available quota is needed, and signing in does not reset quota.

Claude window activation requires explicit confirmation from the quota source that extra usage is off. CLI quota reports without that information keep activation unavailable, even when monitoring succeeds.

### Antigravity sources and account identity

The Antigravity card shows the email reported by the CLI. Its tray and floating rings follow the signed-in CLI account. If you have pins from an earlier account card, choose **Move matching pins** after a live reading or **Discard old pins**. Previous activation choices and receipts remain saved. If an earlier Antigravity account was hidden, use **Restore hidden accounts** to allow monitoring of the current session. Reset times are estimates based on the countdown shown by the CLI. When the panel reports only that quota is available, the reset time is unknown.

An Antigravity window explicitly reported as **Disabled** keeps its ring and saved pin. If a fresh weekly reading in the same account and model group confirms 0% remaining, its disabled five-hour ring shows **0%** and its tooltip explains **0% available · Weekly limit reached**. Any countdown is labeled **Weekly reset**, with no five-hour pace ring. This describes baseline quota only. AI Credit overages may still allow use. Otherwise, Disabled shows no percentage or countdown. It returns to its normal display when the provider reports an active window.

Accounts remain separate by verified identity, even when email labels match. Direct Claude subscriptions are separate from Claude or GPT allowance supplied by Antigravity. Use a provider's own client to change accounts. The monitor never switches accounts automatically.

**Hide** (the crossed-out eye in Settings) stops monitoring an account without signing out or deleting credentials. **Restore hidden accounts** brings it back.

## Use the monitor

- Click a ring to choose the system-tray quota. It gets a blue outline and a small tray icon.
- Click the pin at a ring's top-right corner to pin or unpin it on the floating monitor. Filled violet means pinned.
- Right-click a ring to show it in the tray, pin it, move it, move its account, or copy its details.
- Drag a ring to reorder it within its account, or drag an account name to reorder accounts. Alt with the arrow keys does the same for a focused ring.
- Hover a ring for percentages, reset times, and pace. Hover a toolbar icon to see what it does.
- **Refresh** shows a spinning icon and **Refreshing…** while eligible accounts are read. A brief result reports updated accounts, no new readings, or a failure. Repeated clicks are disabled until it finishes, and provider cooldowns still apply.
- The floating monitor icon shows or hides the floating monitor. Drag it to move it, double-click it to show the main window, and right-click it for **Size** and **Opacity**. To bring it back on-screen, right-click the tray icon and choose **Center floating monitor**. This shows it in the center of the primary display.
- **Close** or **Esc** hides the main window to the tray. **Esc** also closes Settings. **Quit** exits and stops the quota reader if this app started it.

The thick outer ring shows quota remaining in the provider's color. The thin gray inner ring shows time remaining when the reset time is known. Percentage text turns amber when quota remaining falls below half of time remaining, and red below one quarter.

The main window also shows a compact blue-gray countdown just below the percentage inside each ring. It uses days and hours, hours and minutes, or minutes below one hour. Less than one minute appears as **<1m**. Unknown, expired, or stale resets have no countdown. Hover for the exact reset time. Floating windows keep their percentage-only display.

Under **Settings → Quota appearance**, choose a main-window ring color for each quota type. Antigravity Gemini, Gemini 4 Argon, and Claude and GPT each have their own color picker. An existing shared Antigravity color is retained for all three groups until you edit them separately. **Reset colors to defaults** brings back the original colors, including Antigravity's individual model-group colors. Colors save immediately and persist across restarts. Floating windows, tray icons, stale gray rings, and amber/red pace warnings keep their existing colors.

Rings show short names such as **Codex 5h**. The default tray initials are CX for Codex, CL for Claude, AG for Antigravity Gemini, AC for Antigravity Claude and GPT, and CP for Copilot. Change both under **Quota appearance** in Settings. Names never change colors or account grouping.

In Settings, each account takes one row. **Details** shows the last and next read, session times, and the reading source. The copy icon copies support details without credentials or your account label.

## Stale readings

A gray ring with a **stale** badge preserves the last value that could be read. It does not mean zero, and a missing window never means unlimited. A value read before its window reset is shown as unknown until a new reading arrives. A banner under the account explains the cause and offers one action.

- **Antigravity CLI missing.** Use **Install CLI** in Settings.
- **Antigravity CLI needs sign-in.** Choose **Sign in**, complete the CLI login, then press **Refresh**.
- **Codex didn't accept the session.** Open Codex, or use **Sign in**.
- **Claude Code session expired.** Choose **Sign in** on the account banner or in Settings and complete the browser login. No message is needed, even when your five-hour quota is exhausted. Signing in does not reset your quota. The monitor resumes by itself.
- **Claude Code needs sign-in.** Claude Code reports that it is signed out. Choose **Sign in**. The monitor reads again as soon as Claude Code saves the new session.
- **Codex or Claude Code isn't installed.** Use **Install Codex** or **Install Claude Code**, then **Sign in**.
- **Copilot isn't set up or linked.** Use **Set up Copilot**, then **Connect**.
- **Copilot needs a security-updated Node.js runtime.** Use **Update Node.js** on the banner or in Settings. It shows the winget update for your Node.js package and runs it only after you confirm. If winget doesn't manage your Node.js, it opens the official download page instead. The monitor checks Copilot again within a minute after Node.js changes.
- **No network connection.** Use **Retry**, or wait. The monitor retries every five minutes and again when Windows reconnects or wakes from sleep.
- **The monitor could not interpret the provider response.** Use **Check for updates**. With automatic checks on, the monitor checks once by itself.
- **Reading again after the monitor restarted.** An unreadable response saved before a restart or update is being read again. Wait for the next reading. If it fails again, the unreadable-response banner returns.

If a source becomes unavailable, its cached reading becomes stale. When discovery no longer finds an account, a recent reading can remain live for up to ten minutes. Closing a desktop app does not stop monitoring when its CLI or saved session can still supply quota.

**Refresh** respects provider cooldowns. An unchanged percentage can still be a successful refresh. For **No new readings**, check the next eligible read and any error in **Settings → Details**. Retry schedules are kept across restarts and updates, except that an unreadable-response error is read again as soon as the monitor starts.

## Optional quota window activation

In **Settings → Quota window activation**, turn on **Automatically start idle quota windows**, then choose the account windows to activate. Choices appear only while it is on, and changes save immediately. Turning it off keeps your selections for next time.

AQM waits for **30 minutes of observed inactivity** before sending a short subscription prompt. This uses allowance, including CLI context. The wait is fixed. AQM must remain running. Sleep or gaps in fresh readings restart the wait.

While activation is off, a quiet reminder may appear in the visible main window after three hours of eligible inactivity. **Configure activation** opens Settings without enabling anything. **Later** snoozes for a week, and **Don't show again** stops future reminders. There is no reminder checkbox in Settings. Existing reminder opt-outs and snoozes are preserved. Reminders never send prompts or open windows.

Activation is off by default. Existing on/off choices, account selections, and attempt history are preserved across updates. Earlier 60- or 120-minute waits become 30 minutes. New accounts and windows remain unselected.

Activation supports Codex weekly and direct Claude five-hour and weekly windows. Antigravity activation stays paused because the CLI header supplies a display email without a stable Google account ID.

Selected windows show a short status. Hover a choice for more detail if it is unavailable or waiting. Running windows, stale readings, unknown resets, and exhausted allowance do not trigger activation. An uncertain delivery is never automatically retried. Turning activation off stops future prompts but cannot undo one already sent.

Official clients retain authentication. There is no paid/API fallback, and quota monitoring remains prompt-free. See [activation behavior](window-activation.md) for supported models, eligibility checks, and duplicate prevention.

## Start with Windows

Enable **Start with Windows (in the tray)** in Settings to launch at sign-in. It is off by default and needs no administrator rights. For a portable copy, disable this setting before moving or deleting the folder, then enable it again from the new location.

## CLI updates

**Settings → CLI updates** checks Codex CLI, Claude Code, Antigravity CLI, and Copilot CLI for enabled monitored providers. Automatic release checks run every 24 hours while AQM is running. The schedule survives restarts. **Check for updates** checks sooner, with at least a minute between requests and longer waits when the source asks for them. Quota **Refresh** does not check CLI releases.

A verified newer release shows **Update** beside the installed and available versions. Review the command and confirm before it runs in a visible PowerShell window. Finish active CLI work first. After it finishes, check again to verify the installed version.

**Auto-update** lets AQM apply releases for the selected CLI while AQM is running. It starts off for each provider. AQM waits while the detected CLI executable is running, follows its installation method and release channel, and checks the installed version afterward. An unverified attempt is recorded across restarts. Turn off **Auto-update** to retry manually. Changes to the installation method or channel require selecting **Auto-update** again. Native Codex installations need a CLI that advertises the update command.

Known native, npm, and WinGet installations use their matching official update path. Unknown installations offer **Update instructions**. WinGet packages can arrive after the vendor release, so its command may report that no package update is available yet. Prerelease or unrecognized versions show **Check unavailable** instead of assuming they are current. Claude's user-level stable or latest release preference is respected. Existing minimum-version and Node.js repair guidance remains available when monitoring requires it.

Hover over a successfully checked version to see when it was checked. Failed checks show **Check unavailable**. Disabled providers are neither checked nor offered an update.


## Update or uninstall

The monitor checks GitHub's public releases API without credentials, shortly after launch and then at most every 3 hours. You can disable automatic checks, or use **Check now** in Settings.

When an update is available, the banner offers these choices.

- **Install update** (installed copies). Downloads the installer from the official Agent Quota Monitor release on GitHub, verifies its published SHA-256 checksum, closes the monitor, and opens the installer. Nothing runs if verification fails.
- **Download update**. Opens the release page. Portable users should quit the monitor and replace all extracted files.
- **Later** and **Skip this version**. Postpone the reminder for a day, or hide that release.

Settings, cached quota, and account bindings are preserved. Setup stops a quota reader left over from an earlier run before replacing files, and the app replaces a reader from another version when it starts.

Uninstall the installed version through Windows Installed apps. This removes app files, shortcuts, and this installation's startup entry. Monitor settings and provider accounts are preserved. To remove a portable copy, disable its startup setting, quit, and delete its folder.

## Troubleshooting

- **An account is missing.** Confirm that the official client has a valid session, wait a minute, and press **Refresh**.
- **An Antigravity CLI account is stale.** If the CLI shows a sign-in screen, the monitor checks again after 5 minutes, then 15 minutes, then 30 minutes. Provider cooldowns may extend the wait. Press **Refresh** to check sooner. If all three retries fail with the same sign-in screen, choose **Sign in**, complete the CLI login and press **Refresh**.
- **Claude Code could not read quota.** Open Claude Code and run `/usage` to check its connection. The monitor keeps the last reading marked stale and retries. A failed read alone does not mean you need to sign in again.
- **Claude keeps asking for sign-in.** Check the source in Settings. Update an older Claude Code client to use CLI-managed reads. If the official client itself needs a login, use **Sign in** and finish the browser flow without sending a message.
- **The quota reader is unavailable.** Click the refresh icon, which retries the connection. If it stays unavailable, use **Quit** and reopen the monitor.
- **The portable copy does nothing.** Confirm that the complete archive was extracted.
- **Report a problem or suggest an idea.** Choose **Report it on GitHub** in Settings, or open the [issue page](https://github.com/mahlernim/agent-quota-monitor-windows/issues).

## Privacy and local data

Authentication stays with the official clients. Depending on the source, the monitor invokes a quota-only client command or reads an existing session for a quota request. It does not maintain a separate login, refresh tokens itself, or store raw credentials in its own data. Official clients may renew their sessions when invoked. Tokens, cookies, and authorization headers are excluded from monitor logs and copied support details. Quota checks send no model prompts. Optional activation sends a short subscription prompt only after explicit opt-in. It has no paid/API fallback. There is no telemetry. CLI release checks read public npm metadata and Google's official Antigravity release manifest without provider credentials.

Quota settings and cached snapshots are encrypted for your Windows user under `%LOCALAPPDATA%\QuotaDashboard`. Non-secret update preferences are stored in your user registry. The quota reader communicates with the app over loopback only. It is intended for a trusted personal computer and does not isolate access from other local processes.

Activation choices and attempt receipts are encrypted separately in `activation.dpapi` in that folder. Receipts contain stable account IDs, timestamps, outcomes, and numeric token counts. They do not contain response text or credentials. Updates preserve this file. Do not delete it to retry an uncertain prompt.

Provider interfaces can change and interrupt readings. See the [release page](https://github.com/mahlernim/agent-quota-monitor-windows/releases/tag/v0.5.6) for release notes and the [development guide](https://github.com/mahlernim/agent-quota-monitor-windows/blob/main/docs/development.md) for building from source.

MIT licensed. Independent project, not affiliated with or endorsed by any supported provider.

Settings offers **Install update** when a new app release is available, or **Download update** for portable copies. The activation switch stays visible while **Choose quota windows** starts folded.
