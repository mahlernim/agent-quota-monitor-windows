# Agent Quota Monitor for Windows

Keep your AI coding quotas in view without opening each provider. Agent Quota Monitor brings OpenAI Codex, Anthropic Claude, Google Antigravity, and GitHub Copilot into one Windows tray app. See what remains, when it resets, and whether your usage is ahead of pace. Pin the quotas you care about to a compact floating monitor.

It uses your official clients' existing sign-ins and sends no model prompts to check quota.

[Visit the website](https://ahn-lab.org/agent-quota-monitor-windows/) for a quick tour and a visual guide to reading quota rings.

**[Download the Windows installer](https://github.com/mahlernim/agent-quota-monitor-windows/releases/download/v0.5.8/agent-quota-monitor-windows-0.5.8-setup-win-x64.exe)** · [Portable ZIP](https://github.com/mahlernim/agent-quota-monitor-windows/releases/download/v0.5.8/agent-quota-monitor-windows-0.5.8-win-x64.zip) · [Release notes](https://github.com/mahlernim/agent-quota-monitor-windows/releases/tag/v0.5.8)

![Main window with grouped quota rings](docs/images/main-window.png)

*Main window. Accounts and quota values shown are sample data.*

![Floating monitor strip pinned above other windows](docs/images/floating-monitor.png)

*Floating monitor. Accounts and quota values shown are sample data.*

## Why use it

- **One place for your coding quotas.** Use any combination of the four supported providers. One provider is enough.
- **Pace, not just percentages.** Each ring compares quota left with time left in its window and warns you in amber or red when you are ahead of pace.
- **Uses your existing sign-ins.** Connect through each provider's official client. Authentication and session renewal stay with that client.
- **Honest when data is old.** Values that could not be refreshed stay visible in gray with the reason, and values from before a reset are shown as unknown.
- **Fixes where you look.** When an account has a problem, a short banner under it explains why and offers the one action that helps.
- **Local and private.** No telemetry or prompts for quota checks. Monitor settings and cached quota are encrypted for your Windows account.
- **Optional idle-window activation.** Start an idle subscription countdown with one short subscription prompt after an observed idle period. Off until you enable it.

## Contents

- [Install](#install)
- [Connect your providers](#connect-your-providers)
- [Read a quota ring](#read-a-quota-ring)
- [Everyday use](#everyday-use)
- [Optional quota window activation](#optional-quota-window-activation)
- [Stale readings and what they mean](#stale-readings-and-what-they-mean)
- [Start with Windows](#start-with-windows)
- [Updates](#updates)
- [Troubleshooting](#troubleshooting)
- [Privacy](#privacy)

## Install

For Windows 10 or 11 on x64. Python and .NET runtimes are bundled. You need an eligible account and the official coding client for each provider you enable.

1. Download and run the [Windows x64 installer](https://github.com/mahlernim/agent-quota-monitor-windows/releases/download/v0.5.8/agent-quota-monitor-windows-0.5.8-setup-win-x64.exe). No administrator rights are needed.
2. Open **Agent Quota Monitor** from the Start menu.
3. Open **Settings** (the gear icon) and tick the providers you use. Changes save right away.
4. Follow the account's setup or sign-in button if needed. Once a reading appears, click a ring to put it in the tray and click its pin to add it to the floating monitor.

**Portable copy.** Download the ZIP, extract **all** files into a permanent folder, and run `agent-quota-monitor-windows.exe`. Do not run it from inside the ZIP. Keep the `backend` folder beside the executable.

The installer and application are unsigned, so Windows may show an unknown-publisher warning.

## Connect your providers

Enable only the providers you use. Existing official sessions are normally discovered within a minute. The first reading may take longer if the provider is unavailable or a cooldown is active.

| Provider | Official source the monitor reads | How to connect |
| --- | --- | --- |
| OpenAI Codex | Codex app or CLI session | Settings, then **Sign in**, or **Install Codex** if it's missing |
| Anthropic Claude (direct subscription) | Claude Code session | Settings, then **Sign in**, or **Install Claude Code** if it's missing |
| Google Antigravity | Antigravity CLI (`agy`) | Settings, then **Install CLI** |
| GitHub Copilot (optional) | GitHub CLI and Copilot SDK | Settings, then **Set up Copilot** and **Connect**. See [Copilot setup](docs/copilot-setup.md) |

A browser-only login may not create the session the monitor reads. Sign in through the official client instead.

If Codex or Claude Code isn't installed, Settings and the main window offer its official installer in place of **Sign in**. The confirmation shows the exact command, and it runs in a visible PowerShell window only after you choose OK. Clients installed while the monitor runs are found within a minute.

The official clients manage their own sessions. If a login needs attention, follow its account banner. Temporary read failures retry automatically and keep the previous reading marked stale.

### Anthropic Claude

The monitor reads the sign-in saved by **Claude Code**, Anthropic's command-line tool. Signing in to the Claude desktop app or claude.ai alone isn't enough, because neither saves a session the monitor can read. Claude Code needs a Claude Pro, Max, Team, or Enterprise plan.

1. In Settings, tick **Anthropic Claude**. If Claude Code is missing, choose **Install Claude Code** and confirm. The official installer runs in a PowerShell window.
2. When it finishes, choose **Sign in**. It can take up to a minute to replace the install button.
3. A Claude Code window and your browser open. Sign in in the browser. If the browser shows a code instead of returning, paste it into the Claude Code window.

The account appears once its quota has been read.

Use Claude Code 2.1.281 or a newer 2.x version for quota reads through its built-in `/usage` command. Claude Code handles authentication and renewal during that read. No message or available model quota is needed. Settings shows **Claude Code CLI (session managed by CLI)**. This source reports the session and all-model weekly windows. Model-specific windows are not currently available through it.

The monitor uses the default Claude Code subscription login. API keys, alternate endpoints, and custom configuration directories set in environment variables do not redirect its reads. Your environment and client settings stay unchanged.

The monitor chooses the newest supported Claude Code it finds among known installation locations. Settings shows the selected version and reading source. If only an older client is available, **Review CLI updates** opens the shared version checks. A verified newer release offers the official update for that installation, after confirmation. When it finishes, the monitor detects the updated client and switches readers automatically.

Older clients, or clients whose version cannot be checked, retain the saved-session reader. Settings explains why and shows its expiry. A failed version check is retried after five minutes. Update an outdated client before repeating sign-in. If the official client itself reports that you are signed out, use **Sign in**. Signing in does not reset quota.

### Google Antigravity

AQM opens the official Antigravity CLI in a background terminal and reads its built-in `/usage` panel. The email shown by the CLI labels the current session. A valid saved Google sign-in is reused.

- **Install CLI** appears in Settings when `agy` is missing. It first shows Google's exact install command, `irm https://antigravity.google/cli/install.ps1 | iex`, and runs nothing unless you confirm.
- After you confirm, a visible PowerShell window runs that official installer, then `agy -p /usage`. Sign in through your browser if it opens. After sign-in, press **Refresh**.
- You can also install it yourself from the [official instructions](https://antigravity.google/docs/cli/install), run `agy -p /usage` once, and press **Refresh**.
- Gemini CLI is a different product and does not report Antigravity subscription quota.
- API-key and custom-provider modes are not supported for subscription monitoring.

For enabled Antigravity monitoring, **Settings → CLI updates** checks for newer CLI releases. **Update** runs the official `agy update` command after confirmation for the standard native installation. Finish active CLI work first. The update keeps your normal settings and plugins. After it finishes, check CLI updates again to verify the version.

The Antigravity card shows the email reported by the CLI. Its tray and floating rings follow the signed-in CLI account. If you have pins from an earlier account card, choose **Move matching pins** after a live reading or **Discard old pins**. Previous activation choices and receipts remain saved. If an earlier Antigravity account was hidden, use **Restore hidden accounts** to allow monitoring of the current session. Reset times are estimates based on the countdown shown by the CLI. When the panel reports only that quota is available, the reset time is unknown.

### Accounts stay separate

Accounts are matched by stable provider identity, never by email label, so two accounts with the same address stay separate. Direct Claude subscriptions are kept apart from the Claude and GPT allowance supplied by Antigravity. To change accounts, use the provider's own client.

**Hide** (the crossed-out eye in Settings) stops monitoring an account. It does not sign you out or touch credentials. **Restore hidden accounts** brings it back.

## Read a quota ring

The thick outer ring is quota remaining, drawn in the provider's color. The thin gray ring inside it is time remaining in the current window. It appears only when the reset time is known.

In the main window, a compact blue-gray countdown sits just below the percentage inside each ring. It shows days and hours, hours and minutes, or minutes below one hour. Less than one minute appears as **<1m**. Unknown, expired, or stale resets have no countdown. Hover for the exact reset time. Floating windows keep their percentage-only display.

Under **Settings → Quota appearance**, choose a main-window ring color for each quota type. Antigravity Gemini, Gemini 4 Argon, and Claude and GPT each have their own color picker. An existing shared Antigravity color is retained for all three groups until you edit them separately. **Reset colors to defaults** brings back the original colors, including Antigravity's individual model-group colors. Colors save immediately and persist across restarts. Floating windows, tray icons, stale gray rings, and amber/red pace warnings keep their existing colors.

The percentage turns **amber** when quota remaining falls below half of time remaining, and **red** below one quarter. For example, with 80% of the window left, amber starts under 40% quota and red under 20%. Without timing data there is no pace warning.

Hover any ring for exact values, the reset time, pace, and, when something is wrong, what to do about it.

An Antigravity window explicitly reported as **Disabled** keeps its ring and saved pin. If a fresh weekly reading in the same account and model group confirms 0% remaining, its disabled five-hour ring shows **0%** and its tooltip explains **0% available · Weekly limit reached**. Any countdown is labeled **Weekly reset**, with no five-hour pace ring. This describes baseline quota only. AI Credit overages may still allow use. Otherwise, Disabled shows no percentage or countdown. It returns to its normal display when the provider reports an active window.

Gemini 4 Argon appears as a separate **Argon 7d** ring when reported by the Antigravity CLI. Its quota and reset stay separate from the other Gemini windows. You can pin it, select it for the tray, customize its label, or choose its display color.

## Everyday use

- **Click a ring** to show that quota in the system tray. The chosen ring gets a blue outline and a small tray icon.
- **Click the pin** at a ring's top-right corner to pin or unpin it on the floating monitor. Filled violet means pinned.
- **Right-click a ring** to show it in the tray, pin it, move it, move its account, or copy its details.
- **Drag a ring** to reorder it within its account, or **drag an account name** to reorder accounts. With the keyboard, press Alt with the arrow keys on a focused ring. Pins and the tray choice follow their rings.
- **Toolbar icons.** Refresh, floating monitor, Settings, and Quit. Hover an icon to see what it does.
- **Refresh feedback.** The refresh icon spins with a “Refreshing…” label while the reader works. A brief message reports updated accounts, no new readings, or a failure. Provider cooldowns still apply, and repeated clicks are disabled until the refresh finishes.
- **Floating monitor.** Drag to move it, double-click to open the main window, and right-click for **Size** (75 to 200%) and **Opacity** (35 to 100%). Its size, opacity, and position are remembered. To bring it back on-screen, right-click the tray icon and choose **Center floating monitor**. This shows it in the center of the primary display.
- **Close** or **Esc** hides the main window to the tray. **Quit** exits and stops the quota reader it started.

### Names on rings

Rings show short names such as **Codex 5h** or **Gemini 7d**. The default tray initials are CX for Codex, CL for Claude, AG for Antigravity Gemini, AC for Antigravity Claude and GPT, and CP for Copilot. Change both under **Quota appearance** in Settings. Long names are narrowed to fit, and the floating monitor falls back to initials when a name doesn't fit. Names never change colors or which account a ring belongs to.

### Settings

Each account takes one row with its status. **Details** shows the last and next read, session times, and the reading source. The copy icon copies support details without credentials or your account label. To reorder accounts there, choose **Edit order**, drag rows or press Alt with Up and Down, then **Save order**. **Esc** closes Settings, or discards an unsaved order first.

## Stale readings and what they mean

A gray ring with a **stale** badge shows the last value the monitor could read. It never means zero, and a missing window never means unlimited. A banner under the account explains the cause and offers the fix.

| Banner | What it means | Action |
| --- | --- | --- |
| The Antigravity CLI is missing | Quota monitoring requires the official CLI | Choose **Install CLI** |
| The Antigravity CLI needs sign-in | The CLI repeatedly requested sign-in | Choose **Sign in**, complete the CLI login, then press **Refresh** |
| Codex didn't accept the saved session | The Codex session lapsed | Open Codex, or **Sign in** |
| Claude Code is too old for CLI-managed reads | An older client is using the saved-session reader | Choose **Review CLI updates**, check for a newer version, and confirm the update |
| Your Claude Code session expired | The saved Claude Code session needs renewal | Update an outdated client first, or choose **Sign in** if the official login needs attention |
| Claude Code needs sign-in | Claude Code reports that it is signed out, for example after it could not renew its session | **Sign in**. The monitor reads again as soon as Claude Code saves the new session |
| Codex or Claude Code isn't installed | No official client was found | **Install Codex** or **Install Claude Code** |
| GitHub Copilot isn't set up yet, or Copilot is set up | Setup is incomplete, or no GitHub account is linked | **Set up Copilot**, then **Connect** |
| Copilot needs a security-updated Node.js runtime | The installed Node.js is older than the patched minimum | **Update Node.js** and confirm the winget update. If winget doesn't manage your Node.js, update it the way it was installed |
| No network connection | Requests couldn't reach the provider | **Retry**, or wait. The monitor also retries when Windows reconnects or wakes |
| The provider's secure connection could not be verified | Certificate validation failed | Check the PC clock and Windows certificate updates. The last successful reading is retained |
| The monitor could not interpret the provider response | The response contains data the monitor does not recognize | **Check for updates** |
| Reading again after the monitor restarted | An unreadable response saved before a restart or update is being read again | Wait. The next reading replaces it |
| Reset since the last read (ring tooltip) | The window reset after the value was read | Wait for the next reading. The old value is hidden |

If a source becomes unavailable, its cached reading becomes stale. When discovery no longer finds an account, a recent reading can remain live for up to ten minutes. Closing a desktop app does not stop monitoring when its CLI or saved session can still supply quota.

**Refresh** reads eligible accounts without bypassing provider cooldowns. An unchanged percentage can still be a successful refresh. If it reports no new readings, open **Settings → Details** to see the next eligible read and any error. Retry schedules are kept across restarts and updates. An unreadable-response error is the exception. It is read again as soon as the monitor starts, so an update that fixes it takes effect right away.

## Start with Windows

Settings has an optional **Start with Windows (in the tray)** switch. It is off by default and needs no administrator rights. For a portable copy, turn it off before moving the folder, then turn it on again from the new location.

## CLI updates

**Settings → CLI updates** checks Codex CLI, Claude Code, Antigravity CLI, and Copilot CLI for enabled monitored providers. Automatic release checks run every 24 hours while AQM is running. The schedule survives restarts. **Check for updates** checks sooner, with at least a minute between requests and longer waits when the source asks for them. Quota **Refresh** does not check CLI releases.

A verified newer release shows **Update** beside the installed and available versions. Review the command and confirm before it runs in a visible PowerShell window. Finish active CLI work first. After it finishes, check again to verify the installed version.

**Auto-update** lets AQM apply releases for the selected CLI while AQM is running. It starts off for each provider. AQM waits while the detected CLI executable is running, follows its installation method and release channel, and checks the installed version afterward. An unverified attempt is recorded across restarts. Turn off **Auto-update** to retry manually. Changes to the installation method or channel require selecting **Auto-update** again. Native Codex installations need a CLI that advertises the update command.

Known native, npm, and WinGet installations use their matching official update path. Unknown installations offer **Update instructions**. WinGet packages can arrive after the vendor release, so its command may report that no package update is available yet. Prerelease or unrecognized versions show **Check unavailable** instead of assuming they are current. Claude's user-level stable or latest release preference is respected. Existing minimum-version and Node.js repair guidance remains available when monitoring requires it.

Hover over a successfully checked version to see when it was checked. Failed checks show **Check unavailable**. Disabled providers are neither checked nor offered an update.

## Updates

The monitor checks GitHub for a new release shortly after startup and then at most every 3 hours. When a release is available, a banner appears in the main window.

- **Install update** (installed copies only) downloads the installer from the official Agent Quota Monitor release on GitHub, verifies it against the published SHA-256 checksum, closes the monitor, and opens the installer. Nothing is installed without your confirmation, and nothing runs if verification fails.
- **Download update** opens the release page instead. Portable copies always use this. Quit the monitor before replacing the extracted files.
- **Later** postpones the reminder for a day. **Skip this version** hides that release.

**Check now** in Settings checks immediately. When a release is available, use **Install update** there, or **Download update** for a portable copy. You can turn off automatic checks there. Settings, cached quota, and account bindings are kept across updates.

To uninstall, use Windows **Installed apps**. App files, shortcuts, and the startup entry are removed. Monitor settings and provider accounts are kept.

## Troubleshooting

- **An account is missing.** Sign in through the provider's official client, wait a minute, then press **Refresh**.
- **An Antigravity CLI account is stale.** If the CLI shows a sign-in screen, the monitor checks again after 5 minutes, then 15 minutes, then 30 minutes. Provider cooldowns may extend the wait. Press **Refresh** to check sooner. If all three retries fail with the same sign-in screen, choose **Sign in**, complete the CLI login and press **Refresh**.
- **Claude says the session expired, but Claude Code is open.** Older clients use the saved-token reader. Update Claude Code to use CLI-managed reads. If the official client still requires a new login, choose **Sign in** and complete the browser login. No message is needed, even when your five-hour quota is exhausted. Signing in does not reset your quota.
- **Claude Code could not read quota.** Open Claude Code and run `/usage` to check its connection. The monitor keeps the last reading marked stale and retries automatically. A failed quota read alone does not mean you need to sign in again.
- **Codex says the session wasn't accepted.** Open the Codex app or CLI. If that doesn't help, use **Sign in**.
- **Codex Sign in stops right away.** The Codex client exited before sign-in started. Update it with `npm install -g @openai/codex@latest`, check `~/.codex/config.toml`, or sign in through the Codex app.
- **Claude says the read was rejected.** Check `claude auth status`, open Claude Code to let it renew its session, and press **Refresh**. If it still fails, sign in again through Claude Code.
- **Copilot shows nothing.** Choose **Set up Copilot** in Settings, then **Connect**. See [Copilot setup](docs/copilot-setup.md).
- **The quota reader is unavailable.** Click the refresh icon, which retries the connection. If it stays unavailable, use **Quit** and reopen the monitor. After an upgrade, the monitor replaces a reader left over from the previous version automatically.
- **The portable copy does nothing when launched.** Make sure the whole ZIP was extracted, including the `backend` folder.
- **An update could not be verified.** Nothing was installed. Try again later or use **Download update**.
- **Something else is wrong, or you have an idea.** Choose **Report it on GitHub** in Settings, or open the [issue page](https://github.com/mahlernim/agent-quota-monitor-windows/issues). Include the copied account details rather than screenshots of your quota.

## Optional quota window activation

The activation switch stays visible in Settings. Expand **Choose quota windows** to view or change individual selections. These details start folded.

In **Settings → Quota window activation**, turn on **Automatically start idle quota windows**, then choose the account windows to activate. Choices appear only while it is on, and changes save immediately. Turning it off keeps your selections for next time.

AQM waits for **30 minutes of observed inactivity** before sending a short subscription prompt. This uses allowance, including CLI context. The wait is fixed. AQM must remain running. Sleep or gaps in fresh readings restart the wait.

While activation is off, a quiet reminder may appear in the visible main window after three hours of eligible inactivity. **Configure activation** opens Settings without enabling anything. **Later** snoozes for a week, and **Don't show again** stops future reminders. There is no reminder checkbox in Settings. Existing reminder opt-outs and snoozes are preserved. Reminders never send prompts or open windows.

Activation is off by default. Existing on/off choices, account selections, and attempt history are preserved across updates. Earlier 60- or 120-minute waits become 30 minutes. New accounts and windows remain unselected.

Activation supports Codex weekly and direct Claude five-hour and weekly windows. Antigravity activation stays paused because the CLI header supplies a display email without a stable Google account ID.

Selected windows show a short status. Hover a choice for more detail if it is unavailable or waiting. Running windows, stale readings, unknown resets, and exhausted allowance do not trigger activation. An uncertain delivery is never automatically retried. Turning activation off stops future prompts but cannot undo one already sent.

Official clients retain authentication. There is no paid/API fallback, and quota monitoring remains prompt-free. See [activation behavior](docs/window-activation.md) for supported models, eligibility checks, and duplicate prevention.

## Privacy

- Authentication stays with the official clients. Depending on the source, the monitor invokes a quota-only client command or reads an existing session for a quota request. It does not maintain a separate login, refresh tokens itself, or store raw credentials in its own data.
- Official clients may renew their sessions when invoked. Tokens, cookies, and authorization headers are excluded from monitor logs and copied support details.
- Quota monitoring sends no model prompts. Optional window activation sends one short subscription prompt only for accounts you explicitly select and enable. There is no proxy routing or paid/API fallback.
- Settings and cached quota are encrypted for your Windows account under `%LOCALAPPDATA%\QuotaDashboard`. Non-secret update preferences are stored in your user registry.
- Activation preferences and attempt receipts are encrypted separately in `activation.dpapi` in that same folder. Receipts retain stable account IDs, timestamps, outcomes, and numeric token counts, never prompt responses or credentials.
- The quota reader talks to the app over loopback only. It is meant for a trusted personal computer and does not isolate access from other local programs.
- There is no telemetry. AQM update checks use GitHub's public releases API. CLI release checks use public npm metadata and Google's official Antigravity release manifest, without provider credentials.

Some provider interfaces are internal and can change without notice. The monitor shows only the quota windows a source reports. Missing data is never treated as unlimited.

## More

- [Windows guide](docs/windows.md), included in the portable ZIP
- [Provider interfaces](docs/provider-evidence.md)
- [Building and contributing](docs/development.md)
- [Third-party notices](THIRD-PARTY-NOTICES.md)

MIT licensed. Independent project, not affiliated with or endorsed by any of the supported providers.
