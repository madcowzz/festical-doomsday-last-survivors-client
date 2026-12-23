# Auto Bounty — Battle Royale match lifecycle

Scope: `FesticalDoomsday.Client.Core` backend (`BackendService.Account`) and the
Avalonia/WPF account cards. Auto Bounty is the automated `EatChicken` (solo
Battle Royale) loop. It runs alongside Auto Farm, persists its per-account
enabled flag, and keeps the account on the world map while the match runs
server-side.

## State machine

```text
                 saved ON / enabled
   Off ───────────────────────────────► NeedInfo
    ▲                                      │  PairingInfo (0x30D6)
    │                                      ├─ status 1 NotPairing ──► Ready
    │                                      ├─ status 2 InPairing ───► Pairing
    │                                      ├─ status 3 InBattle ────► InBattle
    │                                      ├─ status 4 Maintenance ──► Maintenance
    │                                      ├─ error 14000 ──────────► Off (unavailable)
    │                                      └─ other error ──────────► NeedInfo
    │
    │   Ready ──► Registering ──► Pairing ──► InBattle ──► Ended
    │       │          │             │           │
    │       │          └─ error ─────┴───────────┴──► Failed (backoff)
    │       └─ no free hero/troop: stay Ready/NeedInfo, retry on next tick
    │
    └── disabled / error 14000
```

`BackendService.BountyPhase` values: `Off`, `NeedInfo`, `Ready`, `Registering`,
`Pairing`, `InBattle`, `Ended`, `Failed`, `Maintenance`.

The worker `BountyTick` runs every 750 ms while enabled:

1. If phase is `InBattle`, ensure `TempLeave` has been requested (see below).
2. If the next action is due, send the pairing-info poll (`0x30D5`).
3. `Ready` selects a free formation and sends Pairing Register (`0x30D7`).
4. `Ended`/`Failed`/`Maintenance` back off before polling again.

## Wire messages

| Message | Direction | Fields / meaning |
|---|---|---|
| `0x30D5` `EatChickenPairingInfoRequest` | client → game | Empty poll. |
| `0x30D6` `EatChickenPairingInfoReply` | game → client | `Status` (1 NotPairing, 2 InPairing, 3 InBattle, 4 Maintenance), optional saved `Army`, `ErrorCode` field 99 (14000 = unavailable). |
| `0x30D7` `EatChickenPairingRegisterRequest` | client → game | `ArmyArray` with one hero and one troop (`Hero1`, `InitTroops`, `CurrentTroops`). |
| `0x30D8` `EatChickenPairingRegisterReply` | game → client | `ErrorCode` and registered `ArmyArray`. 14012 = already pairing; 14010 = formation rejected; 14004/14005 = march limit/already out; 14000 = unavailable. |
| `0x30D4` `EatChickenPairingSucceedNotice` | game → client | `RegionId` field 1, `BeginTime` field 2. Match started server-side. |
| `0x30D1` `EatChickenTempLeaveRequest` | client → game | `RegionId` field 1. Asks the server to return the account to its world region while the match continues in the background. |
| `0x30D2` `EatChickenTempLeaveReply` | game → client | `ErrorCode` field 99. Error 0 = back on the world map. |
| `0x30C7` `EatChickenGameEndDataNotice` | game → client | Match ended; resets the Bounty region/leave state and restores the Auto Farm world view. |
| `0x30E5` `EatChickenPlayerDeadNotice` | game → client | March eliminated; wait for the match to end instead of registering a second one. |

`0x30B0 EatChickenIntoInstanceRequest` is intentionally **not** sent. The game
does not require the client to enter the Battle Royale instance to compete: the
match runs server-side, but the server still considers the account to be in the
match region after pairing. Sending `IntoInstance` would move the client farther
into the instance flow and force an extra `TempLeave`; skipping it keeps the
flow to one `PairingSucceed` → one `TempLeave`.

`0x30F8 EatChickenLeaveRequest` / `0x30F9 LeaveReply` (definitive match leave)
are present only as protocol metadata; Auto Bounty does not use them. The
automated flow relies on `TempLeave` to return to the world map while keeping
the match result/tickets.

## Formation selection

`GetBusyBountyHeroes()` is the availability authority. A hero is busy when it
is:

- a configured hero of an enabled Auto Farm slot, or
- a hero in an active/live `0x278D` march.

`GetAvailableBountyArmy()` uses the saved army if it is still available and the
troop stack is owned; otherwise it picks the highest-level non-busy hero and the
lowest-count owned troop stack (at least one unit). The `TROOP` constraint only
requires an owned count ≥ 1. Availability is checked when the army is picked,
not when the saved `BountyAutoEnabled` flag is restored at startup, so a roster
that arrives after login cannot turn a saved ON setting into OFF.

On registration error 14000 the account becomes `unavailable`, the runtime
`_bountyAuto` flag is turned off, and the setting is not retried for that
session; the other accounts continue. Formation error 14010 drops the cached
army so the next tick re-picks it.

## Pairing and returning to the world map

`PairingSucceed` (`0x30D4`) is the match-start boundary:

- `_bountyRegionId` records the match region.
- `_bountyLeftInstance` is set to `false` because the server has placed the
  account in the match region even though no `IntoInstance` request was sent.
- `TempLeave` (`0x30D1`) is scheduled for the recorded match region.
- If a Bounty-region `0x278D MapData` snapshot arrives first, it is ignored for
  Auto Farm and its `RegionId` is used to send `TempLeave` if needed.
- `TempLeaveReply` (`0x30D2`, error 0) sets `_bountyLeftInstance = true`,
  restores the Auto Farm world view with `ViewMap` for the castle region, and
  lets Auto Farm dispatch again.
- A rejected `TempLeaveReply` retries after a short delay. A request is sent
  once; if no reply arrives, the retry interval is 15 seconds.
- `PairingInfo` status 3 (`InBattle`) on a fresh login also schedules
  `TempLeave` unless a fresh world `0x278D` snapshot already proves the account
  is on the world map. Once `_bountyLeftInstance` is true, later polls do not
  reset it.

While `BountyPhase` is `InBattle` and `_bountyLeftInstance` is still false,
Auto Farm emits one `waiting_map` status and waits for the region transition
(not a permanent pause). During `Registering` and `Pairing`, Auto Farm is not
paused. A fresh world `MapData` snapshot or an accepted `TempLeave` immediately
clears the pause.

## MapData filtering

`0x278D MapData` is a server push; `0x278C MapDataRequest` has no body and
answers for the server's current map.

- A world-region snapshot (`RegionId == _farmRegionId`) is accepted and can
  prove the account is back on the world map.
- A Bounty-region snapshot (different from `_farmRegionId`) is ignored while a
  Bounty match is active; it is never adopted as the Auto Farm world snapshot.
- `RequestFreshMapData` is blocked while the account is in the active Bounty
  match region and allowed after `TempLeave` has returned it to world.
- `0x350A MsgMS2GSUpdatePlayerMapDataRequest` carries `RegionId` + `MapData` but
  is a server-internal Master-to-Game message, not a client request. The client
  never sends it.

## Coexistence with Auto Farm

Bounty and Auto Farm can run together when their formations are disjoint. The
Bounty army is chosen from heroes not used by enabled farm slots or active
marches; Auto Farm does not stop Bounty merely because a farm plan is started.
A conflict-free farm keeps its world-map refresh and dispatches during the
match. The only pause is the short `InBattle && !_bountyLeftInstance` window
while returning from the match region.

## Persistence and UI state

- Account JSON key: `bounty_auto_enabled` (written on every `bounty_auto`
  command; restored via `ConfigureBountyPersistent` after the farm plan is
  restored, not in the middle of login).
- Account card `bounty_state` event maps to:
  - `off` → `Bounty OFF` (grey)
  - `on` → `Bounty` (green)
  - `in_battle` → `Bounty` (yellow)
  - `unavailable` → `Bounty OFF` (unavailable tooltip)
- `bounty_spin` / `bounty_tickets` events drive the Bounty Ground turntable
  separately; spinning is funded by Bounty Tickets and is not part of the
  match-entry lifecycle.

## Related docs

- [Auto Farm lifecycle](auto-farm-lifecycle.md) — march reconciliation,
  `MapData`, region handling, and slot state machine.
- [Server API](api-server.md) — `bounty_auto`, `bounty_spin`, and per-account
  reconnect endpoints.
