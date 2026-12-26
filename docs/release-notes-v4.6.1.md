# Release Notes — Version 4.6.1

Thanks to **iramilevitch** for [PR #4](https://github.com/madcowzz/festical-doomsday-last-survivors-client/pull/4)
(daily free survivor hire, console crash fix, `capture-dump`).

## Auto Reconnect

- **Duplicate-login reconnect minutes restored**: the Account Settings dialog
  and the bulk Auto Reconnect command send `duplicate_login_minutes` again and
  copy it onto the session, so the *On duplicate login, reconnect after
  (minutes)* setting is persisted and applied.

## Included from 4.6.0

- Daily free survivor hire flow, Auto Survivor Hire switch and statistics.
- Console log-flood crash fix (`Invalid Arrange rectangle`), quieter console,
  capped crash log.
- Per-account Alliance Auto Help mode persisted in `alliance_help_mode`, daily
  assist contribution and throttled assist notices.
- Structured JSONL session log (`--json-log`, `--log-frames`,
  `FESTICAL_JSON_LOG`) and CLI `capture-dump`.
- Single-use Auto Farm MapSearch result.

## Release assets

- Desktop clients: `FesticalDoomsdayClient-{windows-x64,linux-x64,macos-arm64,macos-x64}.7z`
- Windows WPF client: `FesticalDoomsdayClient.Wpf-windows-x64.7z`
- CLI: `FesticalDoomsdayClient.Cli-{windows-x64,linux-x64,macos-arm64,macos-x64}.7z`
- API Server: `FesticalDoomsdayServer-{windows-x64,linux-x64,macos-arm64,macos-x64}.7z`
- Core: `FesticalDoomsday.Client.Core-net10.0.zip` and `FesticalDoomsday.Client.Core-net10.0.nupkg`
