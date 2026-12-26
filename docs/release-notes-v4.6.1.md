# Release Notes — Version 4.6.1

Thanks to **iramilevitch** for [PR #4](https://github.com/madcowzz/festical-doomsday-last-survivors-client/pull/4),
which brought the daily free survivor hire, the console crash fix and the
`capture-dump` diagnostic command.

## Auto Reconnect

- **Duplicate-login reconnect delay**: when the game server kicks an account
  with a duplicate-login notice (`0x27A5`), the client no longer reconnects
  immediately. The account waits the configured number of minutes before Auto
  Connect brings it back, leaving the session free for another device. The
  value (0 = stay offline) is per account: set it from Account Settings or the
  bulk Auto Reconnect commands, persisted in the account JSON as
  `auto_reconnect_duplicate_login_minutes` and sent to the session as
  `duplicate_login_minutes`. A manual connect/disconnect, turning Auto
  Reconnect off, or closing the client cancels the pending reconnect.

## Daily free survivor hire

- **Full daily free survivor hire flow**: request `0x2909`, reply `0x290A`,
  availability notices `0x290B` (normal) and `0x290C` (advanced), and the
  banner state notice `0x33B7`. A free pull sends only the hire type
  (normal or advanced); paid hires are untouched.
- **Auto Survivor Hire switch** in the menu: persisted as
  `survivor_hire_auto_enabled` (command `survivor_free_hire_set`). Every 30
  minutes the backend runs the daily free hire on every connected account,
  one account at a time, skipping banners whose notice reports no free hire.
- **Account statistics**: the stats window now shows daily free hires
  (total, per-banner counts, aggregated rewards and the newest-first hire
  history). SessionStats exposes the data through `account_stats`.

## Account card and rewards

- **Instant card refresh after Auto Collect Rewards**: Alliance Fort claim
  resources are credited to the account base and published immediately, so
  the card, Trading Post form and session stats update without waiting for a
  base notice the server never pushes.

## Console stability

- **Fixed the log-flood crash** (`Invalid Arrange rectangle` from
  `VirtualizingStackPanel.ArrangeOverride` during bulk inserts plus
  scroll-to-end): the console list no longer virtualizes, flush batches are
  smaller (`ConsoleLinesPerFlush = 40`), the collection trims with slack, and
  the scroll-to-end request is posted at background priority with a guard and
  a `try/catch`.
- **Dispatcher exception handler**: layout `InvalidOperationException` /
  `ArgumentException` are recorded in the crash log and no longer close the
  window.
- **Crash log capped** at 512 KB (trimmed to its newest half at an entry
  boundary); the console log file now includes the date.
- **Quieter console**: per-message `notice` lines keep their level (Debug),
  the alliance assist record and list summary lines are Debug, and the farm
  `stopped` line only prints when the farm was actually running.
- **Window layout**: the selection summary panel is bound again.

## Alliance Auto Help

- **Per-account Auto Help setting**: the mode (`human`, `fast`, `instant`,
  `disabled`) is the switch (`disabled` = off), persisted as
  `alliance_help_mode` in the account JSON and restored at every connect,
  including Auto Connect and duplicate-login recovery. The Avalonia and WPF
  pickers write each account's own setting.
- **Assist contribution**: the day contribution is read from the server's
  `0x28E4` notice and field 2 of the assist list reply. Confirmed helps are
  logged cumulatively with the daily contribution, and repeated assist pushes
  produce one throttled `alliance_assist_request` line per window.

## Diagnostics

- **Structured JSONL session log**: `--json-log[=categories]` on the GUI,
  `FESTICAL_JSON_LOG` on the CLI, and `--log-frames` for raw wire frames.
  Messages go to `logs/session-<utc>-<pid>.jsonl`; frames go to a sibling
  `session-<utc>-<pid>-frames.jsonl`. Both files share a per-run `seq` to
  order events across them. Categories: `farm`, `farm-nodes`, `help`, `log`,
  `frames`. Replaces the old `--farm-log` / `auto-farm-*.jsonl` dumps and
  records outbound frames too.
- **CLI `capture-dump`**: decodes every framed message of a capture file and
  unpacks `compressPackage`, with `--only`, `--stream`, `--direction`,
  `--compact`, `--brief` and `--summary` filters.

## Auto Farm

- **MapSearch result is single-use**: the node returned by the resource
  search is consumed right before the dispatch attempt and dropped on any
  early return, so a stale node is never reused for another march.

## Shared Core and protocol

- Protocol additions: `0x2909` `SurvivorHireRequest`, `0x290A`
  `SurvivorHireReply`, `0x290B` normal / `0x290C` advanced survivor hire
  notices, `0x33B7` survivor hire banner notice, `0x28E4` alliance assist day
  contribution notice, and field 2 `DayContribution` on the assist list reply.
- Account JSON key `alliance_help_mode` owns the Auto Help setting.
- Nullable fixes: `Localizer.Format` arguments and the opcode layout writer
  field; transport test awaits its server task.

## Release assets

- Desktop clients: `FesticalDoomsdayClient-{windows-x64,linux-x64,macos-arm64,macos-x64}.7z`
- Windows WPF client: `FesticalDoomsdayClient.Wpf-windows-x64.7z`
- CLI: `FesticalDoomsdayClient.Cli-{windows-x64,linux-x64,macos-arm64,macos-x64}.7z`
- API Server: `FesticalDoomsdayServer-{windows-x64,linux-x64,macos-arm64,macos-x64}.7z`
- Core: `FesticalDoomsday.Client.Core-net10.0.zip` and `FesticalDoomsday.Client.Core-net10.0.nupkg`
