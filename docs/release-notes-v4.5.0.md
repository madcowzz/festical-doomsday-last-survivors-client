# Release Notes — Version 4.5.0

## Auto Farm

Auto Farm now follows what the server says is out, instead of guessing from
node timers. Every live march is identified, tracked and recalled through the
game's own commands.

- **Server-authoritative march list.** The client reads the live march snapshot
  from `0x278D MapData`, the removal notice `0x2794`, the server march timer
  `0x380B` and the target query `0x2966/0x2967`. A slot stays busy while any
  of its heroes is in an authoritative live march, including the walk home,
  and is released only by conclusive evidence.
- **One request for a fresh snapshot, never a timer.** When the local view
  becomes indeterminate, the client sends a single empty `0x278C MapDataRequest`
  for the current world region (coalesced by a short cooldown) and skips it
  when the startup push already delivered a fresh snapshot for that region.
  `0x278C` carries no body.
- **Recall really brings the troops home.** Recall All Marches and per-march
  recall use the game's own MoveBack (`0x2790`) with the server march slot the
  dispatch reply assigned. A recalled march stays visible until it is actually
  home, then the slot flips to Resume.
- **Stop and Pause no longer recall.** Stopping or pausing the farm only stops
  new dispatches; marches already out stay out. Bringing troops home is now the
  explicit **Recall All Marches** action.
- **New Farm Status window.** A separate window lists every active and
  returning march with its node, troops and remaining time, with a
  **Settings** button and **Recall All Marches**. The account card shows a
  live chip count: **Farming N out**.
- **Node level selector refined.** The slot summary shows the load, the
  requested level and the resulting percentage. In Auto mode the reference is
  the lowest level able to hold the allocated load (for example 91.7% of level
  6 for 1,100,000 food) instead of always the highest level, and the manual
  3–7 levels stay available.
- **Pause switch.** A switch next to Save pauses and resumes dispatch without
  touching the marches that are already out.
- **Saved plan closes the window** and confirms the save.
- Localization: the new strings follow the shared JSON locale files, with all
  16 languages kept in sync.

## Auto Bounty — Battle Royale match lifecycle

Auto Bounty and Auto Farm can run together on disjoint formations. The match
runs server-side; the client keeps the account on the world map while it does.

- **No `IntoInstance`.** The client never sends `0x30B0 EatChickenIntoInstanceRequest`;
  the game does not need it to compete.
- **One `TempLeave` back to the world region.** After `PairingSucceed`
  (`0x30D4`) the client returns to the world region with
  `0x30D1 EatChickenTempLeaveRequest`. A rejected reply retries; a lost reply
  is retried after 15 seconds.
- **Bounty-region `MapData` is ignored.** A `0x278D` snapshot from the match
  region is never adopted as the Auto Farm world snapshot, and Auto Farm pauses
  only for the short `InBattle` → world transition, not during Registering or
  Pairing.
- **Fresh login inside a match** (PairingInfo status 3, `InBattle`) also asks
  for `TempLeave`, unless a fresh world snapshot already proves the account is
  on the world map. Later polls never reset a completed return.
- **Saved state restored after login**, after the farm plan, without turning a
  saved ON setting into OFF when the roster has not arrived yet.
- **Formation availability** comes from heroes not used by enabled farm slots
  or active marches, plus an owned troop stack with at least one unit.
- **Game end** (`0x30C7`) and the player-dead notice (`0x30E5`) end the cycle
  cleanly and restore the world view.
- Full flow: [bounty-lifecycle.md](bounty-lifecycle.md) and
  [auto-farm-lifecycle.md](auto-farm-lifecycle.md).

## Auto Reconnect

- **Per-account Auto Reconnect** with its own timeout in seconds and maximum
  attempt count. The card and the ☰ menu can turn it on or off for one account
  or for the selection.
- **Duplicate login is not fought.** The GameServer kickout notice
  (`0x27A5 MsgGS2CLKickoutNotice`, reason `DuplicateLogin`) is now logged with
  its reason code and skips the immediate reconnect, so two clients do not
  keep kicking each other out.
- **Delayed reconnect after a duplicate login.** New Account Settings field
  **On duplicate login, reconnect after (minutes, 0 = off)** (0–1440). When set
  and Auto Reconnect is ON, the account reconnects after that many minutes
  instead of never — useful to open a session elsewhere and come back
  automatically. The pending timer is cancelled by a manual connect,
  disconnect, turning Auto Reconnect OFF or shutdown.
- Other kickout reasons (`ServerShutDown`, `KeepLiveTimeout`, `FloodMessage`,
  `BanAccount`, ...) are logged and keep the normal Auto Reconnect behavior.
- New account JSON key: `auto_reconnect_duplicate_login_minutes`.

## Account files

- **Atomic account JSON writes.** All account file reads and writes go through
  one store with per-file locking, a temporary file plus flush and atomic
  replace, so a crash cannot leave a half-written account file.
- **Automatic backups.** The previous content is kept as a `.bak` before every
  write.
- **Recovery.** The known trailing-brace corruption is repaired on read, and
  unreadable files are preserved as `.corrupt-*` instead of being dropped.

## Diagnostics

- **Managed crash logs.** Startup, unhandled exceptions and unobserved task
  exceptions are written with process id and source, also without the crash
  flag.
- **Windows crash dumps.** On Windows the client registers WER LocalDumps for
  `FesticalDoomsdayClient.exe` (full dumps, up to 10) under
  `%LOCALAPPDATA%\FesticalDoomsday\CrashDumps`.

## API Server

- **Per-account Auto Reconnect**:
  `POST /api/v1/accounts/reconnect` with
  `{ "account", "enabled", "timeoutSeconds"?, "retries"?, "duplicateLoginMinutes"? }`
  (command `configure_auto_reconnect`).
- **Active and returning marches**:
  `GET /api/v1/accounts/farm/marches?account=<path>` (waits briefly for a
  fresh snapshot; `504` when no usable snapshot arrives).
- **Recall marches**:
  `POST /api/v1/accounts/farm/march/recall` with `{ "account", "marchIndex" }`
  and `POST /api/v1/accounts/farm/marches/recall-all` with `{ "account" }`.
  An accepted recall is not proof the army is home: check
  `/accounts/farm/marches`, where `0x2794` releases the march.
- Details: [api-server.md](api-server.md).

## Shared Core and protocol

- Protocol additions: `0x27A5` KickoutNotice with `KickoutReason`,
  `0x2966/0x2967` GetMarchTargetData, `0x30D1/0x30D2` EatChickenTempLeave,
  `0x278C` MapDataRequest with an empty body.
- Removed: `0x30B0 EatChickenIntoInstanceRequest/Reply` and their bindings.
- Dead MapData debug logging and unused Auto Farm helpers removed.

## Release assets

- Desktop clients: `FesticalDoomsdayClient-{windows-x64,linux-x64,macos-arm64,macos-x64}.7z`
- Windows WPF client: `FesticalDoomsdayClient.Wpf-windows-x64.7z`
- CLI: `FesticalDoomsdayClient.Cli-{windows-x64,linux-x64,macos-arm64,macos-x64}.7z`
- API Server: `FesticalDoomsdayServer-{windows-x64,linux-x64,macos-arm64,macos-x64}.7z`
- Core: `FesticalDoomsday.Client.Core-net10.0.zip` and `FesticalDoomsday.Client.Core-net10.0.nupkg`
