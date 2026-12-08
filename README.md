# AI Limits Widget

A small always-on-top Windows widget that shows how much of your AI coding-assistant
usage limits you have used: the 5-hour session window and the weekly window of
**Codex** and **Claude Code**, with the time left until each one resets.

## Why it exists

If you work with Codex and Claude Code side by side, the limit you run into is
usually the 5-hour session window, and you find out about it in the middle of a task.
Each tool can tell you where you stand, but only inside itself, and only when you ask.
A glanceable widget in the corner of the screen lets you plan: hand the long refactor
to the assistant with headroom, or finish the current task before a window runs out.

The second reason is how the numbers are obtained. Usage-limit tools are tempting to
build by reading another product's login token and calling its private endpoints.
That means handling credentials you do not own, refreshing them behind the product's
back, and depending on APIs that can change or be withdrawn at any time. This widget
does none of that. It only uses interfaces each product documents for this kind of
integration, and it never reads, refreshes, stores or sends any product's credentials.
Where no such interface exists, the card stays empty rather than cutting a corner.

## What it shows

- One card per provider (Codex, Claude) with every limit window it reports:
  usage in percent, a coloured bar (green up to 50%, amber up to 80%, red above), and
  the time until the window resets.
- The plan name for Codex; for Claude, how old the last report is.
- **5H mini mode**: two small cards side by side with the 5-hour windows only.
- Refresh every 2 minutes and on demand; a failing provider does not affect the other.
- Drag anywhere to move, drag the corner grip to scale the whole widget (double-click
  the grip to reset), hide to the tray, "Always on top" and "Start with Windows" in the
  tray menu. Position, scale and mode are remembered.
- Per-monitor DPI aware (PerMonitorV2), so text stays sharp on mixed-DPI setups.

## Requirements

- Windows 10 or 11, x64.
- .NET 9 SDK to build; .NET 9 Desktop Runtime to run a framework-dependent build.
- For the Codex card: the Codex CLI, signed in (`codex login`), reachable as `codex`
  on PATH or through `AI_LIMITS_CODEX_PATH`.
- For the Claude card: Claude Code with a Claude.ai subscription, and the status-line
  bridge from this repository set as its `statusLine` command (see below).

Either card can be used without the other.

## Quick start

```powershell
git clone https://github.com/Yarvixo/ai-limits-widget.git
cd ai-limits-widget
dotnet build -c Release
dotnet test -c Release
.\publish.ps1
.\publish\win-x64\AiLimitsWidget.exe
```

`publish.ps1` writes two files into `publish\win-x64`: the widget,
`AiLimitsWidget.exe`, and the Claude status-line bridge,
`ai-limits-claude-statusline.exe`. Add `-SelfContained` to bundle the .NET runtime
(much larger files, nothing to install on the target machine).

For development you can also run the widget straight from source:

```powershell
dotnet run --project .\src\AiLimitsWidget\AiLimitsWidget.csproj
```

### Connect Codex

```powershell
codex login
```

If `codex` is not on PATH (for example, it was installed as part of a desktop app),
set `AI_LIMITS_CODEX_PATH` to the full path of the Codex executable. The card's
"Sign in to Codex" button opens a PowerShell window running `codex login`.

### Connect Claude Code

Add a `statusLine` entry to Claude Code's settings file (`~/.claude/settings.json`,
i.e. `%USERPROFILE%\.claude\settings.json`), pointing at the bridge:

```json
{
  "statusLine": {
    "type": "command",
    "command": "\"C:/path/to/ai-limits-claude-statusline.exe\""
  }
}
```

The Claude card's "Copy status line setting" button copies this entry with the real
path of the bridge next to the widget. Keep your other settings; only add the key.
Claude Code then shows a short line such as `5h 24% | 7d 41%` under the prompt, and the
widget picks the same numbers up within two minutes.

**Already have a status line?** Call the bridge from your own script with `--quiet`
and pass it the same input, for example in bash:

```bash
input=$(cat)
printf '%s' "$input" | "C:/path/to/ai-limits-claude-statusline.exe" --quiet
printf '%s' "$input" | your-existing-status-line-command
```

## How the data is obtained

```text
AiLimitsWidget (WPF)
  |- Codex card  -> starts `codex app-server --listen stdio://`
  |                 -> JSON-RPC: initialize, initialized, account/rateLimits/read
  '- Claude card -> reads %USERPROFILE%\.ai-limits-widget\claude-rate-limits.json
                       ^
                       | written by ai-limits-claude-statusline.exe,
                       | which Claude Code runs as its statusLine command
                       | and feeds the documented status-line JSON on stdin
```

**Codex.** The widget starts the official Codex CLI in App Server mode as a child
process and talks to it over stdin/stdout with the App Server's JSON-RPC protocol
(one JSON message per line): `initialize`, the `initialized` notification, then
`account/rateLimits/read`. The response lists limit buckets with `primary` and
`secondary` windows (`usedPercent`, `windowDurationMins`, `resetsAt`); the widget shows
each distinct window. The Codex process uses its own stored sign-in. The widget never
opens Codex's configuration or credential files and never sees a token.

**Claude.** Claude Code runs the command configured as `statusLine` and passes it a
JSON document on stdin. For Claude.ai subscribers, Claude Code's own documentation of
that input (shipped with Claude Code; it is what its built-in status-line setup uses)
describes an optional `rate_limits` object with `five_hour` and `seven_day` windows,
each with `used_percentage` (0-100) and `resets_at` (Unix seconds), and a
`spend_limit` window when you work behind a Claude gateway that sets one. The bridge
keeps only those numbers (plus the spend-limit period), writes them to a small JSON
file, prints the short status text, and exits. Session id, paths, model, repository and
cost fields are read past and never stored. The widget then reads that file.

### What it does not do

- It does not read, copy, refresh, store or send any credentials, OAuth tokens or
  API keys of Codex, Claude Code or any other product.
- It does not open or modify the credential or configuration files of either product.
- It does not call any private or undocumented HTTP endpoint. The widget itself makes
  no network requests at all; only the Codex CLI talks to its own service, as it always
  does.
- It sends no telemetry. Nothing leaves your machine because of this widget.

### Files it writes

All in `%USERPROFILE%\.ai-limits-widget` (or the folder in `AI_LIMITS_DATA_DIR`):

- `settings.json`: window position, scale, mini mode and "Always on top".
- `claude-rate-limits.json`: the latest Claude windows from the bridge.

The folder is in the root of the user profile on purpose. Packaged (MSIX) desktop apps
have their writes to `%LOCALAPPDATA%` redirected into a private package folder, so a
Claude Code session running inside such an app would write somewhere the widget cannot
see. The profile root is not redirected.

"Start with Windows" writes one value under
`HKCU\Software\Microsoft\Windows\CurrentVersion\Run`; no administrator rights needed.

## Configuration

Optional environment variables (see `.env.example`; the widget does not load `.env`
files, set them in Windows or in the shell that starts it):

| Variable | Default | Purpose |
| --- | --- | --- |
| `AI_LIMITS_CODEX_PATH` | `codex` from PATH | Full path to the Codex CLI. `.exe` and npm `.cmd` shims both work. |
| `AI_LIMITS_DATA_DIR` | `%USERPROFILE%\.ai-limits-widget` | Folder for settings and the Claude snapshot. Set it for the widget and for Claude Code alike. |

## Limitations

- **Claude data is pushed, not pulled.** Claude Code only runs its status line while a
  session is open, and `rate_limits` appears after the first response of a session.
  With no Claude Code session running, the card shows the last report and its age,
  marks it stale after 15 minutes, and drops a window once its reset time has passed,
  since the old figure no longer says anything.
- **Claude limits need a Claude.ai subscription.** With an API key or a third-party
  cloud provider, Claude Code sends no `rate_limits`, and the card stays empty.
- Several Claude Code sessions write the same file; the most recent report wins. They
  all describe the same account, so this is normally what you want.
- The Codex App Server is marked experimental by the Codex CLI. If a Codex update
  changes `account/rateLimits/read`, the Codex card shows an error until the parser is
  updated; the Claude card keeps working.
- Usage limits change with the vendors' plans. The widget shows whatever windows each
  tool reports; it has no limits of its own built in.
- Windows only (WPF).

## Diagnostics

Check both sources without opening the window:

```powershell
dotnet run --project .\tools\AiLimitsWidget.Probe\AiLimitsWidget.Probe.csproj -c Release
```

| Message | What to do |
| --- | --- |
| `Codex is not available` | Run `codex --version`; if it is not found, set `AI_LIMITS_CODEX_PATH`. Then `codex login`. |
| `Codex returned no active limit windows` | Sign in with `codex login` and refresh. |
| `No Claude data yet` | Set the `statusLine` entry (above), then send one message in Claude Code. |
| `No current Claude data` | Every stored window has reset; open Claude Code and it updates. |
| The window does not appear | Check the tray: another copy may already be running, hidden. |

## Project layout

- `src/AiLimitsWidget.Core`: providers, parsers and models; no UI. `IQuotaProvider` is
  the provider interface; a new provider only has to implement it.
- `src/AiLimitsWidget`: the WPF widget.
- `src/AiLimitsWidget.ClaudeStatusLine`: the Claude Code status-line bridge.
- `tests/AiLimitsWidget.Tests`: MSTest unit tests for both parsers and the snapshot file.
- `tools/AiLimitsWidget.Probe`: console check of both data sources.
- `tools/build-icon.ps1`: rebuilds the multi-size `.ico` from the PNG.
- `publish.ps1`: publishes the widget and the bridge.

## Disclaimer

Not affiliated with or endorsed by OpenAI or Anthropic. Codex and Claude are
trademarks of their respective owners.

## License

MIT, see [LICENSE](LICENSE).

Built by [Yarvixo](https://yarvixo.com).
