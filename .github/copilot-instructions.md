# MixScrims - Guide for Contributors and Coding Agents

## Project Overview

MixScrims is a **SwiftlyS2 plugin** that implements FACEIT-style PUG matches with in-game management. It's a **state machine-driven plugin** that progresses through match phases: Warmup → MapVoting → MapChosen → PickingTeam → KnifeRound → PickingStartingSide → Match.

- **Plugin Framework**: [SwiftlyS2](https://swiftlys2.net) - CS2 server modification framework for .NET 10.0; its docs are cited below by page name
- **Plugin Version**: 1.13.0 (Contract API: 2.11.0)
- **Architecture**: State-based partial classes with shared service layer
- **Key Components**: Main plugin (`MixScrims`), Contract API (`MixScrims.Contract`), state handlers, shared services, announcement system

**Contract v2.0.0 additions (2026-09):** Events, snapshot queries, presentation suppression toggles, and config value getters — see wiki [Events](https://github.com/shmitzas/MixScrims/wiki/API-Reference#events) + [API Integration](https://github.com/shmitzas/MixScrims/wiki/API-Integration). All v1.x methods preserved verbatim; the shared interface key stays `"MixScrims.API"` so existing consumers keep working.

**Contract v2.1.0 additions (2026-09):** Six **match flow drivers** (`CastMapVote`, `CastTimeoutVote`, `CastSurrenderVote`, `CastVoteKickVote`, `PickPlayerForTeam`, `VolunteerAsCaptain`) that close the input hole left by menu suppression, plus two **menu request events** (`CaptainMenuRequested`, `VolunteerCaptainMenuRequested`). Still purely additive.

**Contract v2.8.0 flow-control additions (2026-10):** `SetPhaseProgressionHeld(bool)` / `IsPhaseProgressionHeld()` — see wiki [Flow control](https://github.com/shmitzas/MixScrims/wiki/API-Reference#flow-control). These are **not** suppression: suppression moves presentation, these move authority. Keep the two families apart in docs and naming. v2.8.0 also adds `GetConfiguredMapPool()` returning `MapPoolEntry` records — the `maps.jsonc` pool, state-independent and re-read per call, so it is readable during a match where `GetVoteableMapDisplayNames()` (vote-scoped) is empty. `MapPoolEntry` is `Name` + `Id`; `Id` is never empty, carries the bare workshop id with any `ws:` prefix stripped or an official map name, feeds `ChangeMap()` directly for either kind of map, and `IsWorkshop` is derived from it.

**Contract v2.10.0 menu-renderer additions (2026-11):** read-only members a plugin needs to draw MixScrims' `Core.Menu` menus its own way (see [Integration Points](#shared-api-pattern)), plus typed row data on those menus and the `!mix` control panel. MixScrims stays renderer-agnostic: no renderer ids, raw nodes or markup for one renderer, only component ids, `Tag` values and `IMixScrims` reads.

**Documentation:**
- [Project Wiki](https://github.com/shmitzas/MixScrims/wiki) - Operator guides (installation, configuration, match flow, votes, maps) and the API reference

**Jump to:** [Quick Reference](#quick-reference) • [Match Flow](#match-flow-overview) • [Architecture](#critical-architecture-patterns) • [Development](#development-workflows) • [Config](#config-features-by-category) • [API](#shared-api-pattern) • [Commands](#available-commands) • [Testing](#testing--debugging) • [Pitfalls](#common-pitfalls)

## Quick Reference

**When you need to:**
- **Modify state logic**: Check `src/States/{StateName}/` (Main.cs or Events.cs)
- **Add cross-state features**: Edit `src/StateAgnostic/Main.cs` or `Announcements.cs`
- **Add new commands**: `[Command]` handler in `src/Commands/` + its aliases in `MainConfig.Commands`
- **Extend public API**: Add methods to `IMixScrims.cs` + implement in `MixScrimsService.cs`
- **Change announcements**: Modify `resources/translations/{lang}.jsonc`
- **Adjust match flow**: Edit CFG files in `csgo_configs/` + config.jsonc

**Critical Rules:**
- Always use `mixScrimsService.SetMatchState()` - never modify state directly
- Check players through the disposal-safe helpers in `Shared/Helpers.cs` (see [Player Management](#player-management))
- *Existing exception* marks code that breaks a rule stated here — not a pattern to copy

## Match Flow Overview

**Full Sequence:** Warmup → Map Voting → Map Chosen → Team Picking → Knife Round → Side Selection → Match → Ended

**Key Transitions:**
- **Warmup**: Players `!ready` until `MinimumReadyPlayers` met → advances to Map Voting (or Map Chosen if `SkipMapVoting`)
- **Map Voting**: 30s vote window, highest votes wins → map change → Map Chosen state
- **Map Chosen**: Players `!ready` again after map load → Captains selected (random/volunteer/manual) → Team Picking
- **Team Picking**: Captains alternate picking players via menu (random captain picks first) → Knife Round when complete
- **Knife Round**: Knife-only round, winning team captain gets menu → Side Selection
- **Side Selection**: Winner chooses `!stay` or `!switch` sides → Match starts with `match_start.cfg`
- **Match**: Standard MR12 competitive, team timeouts (vote-based, 3 per team), surrender voting → Surrender (if team votes) OR Ended → resets to Warmup

**Config Shortcuts:** `SkipMapVoting` (uses current map), `SkipTeamPicking` (random teams), `DisableCaptains` (team voting for side selection)

## Critical Architecture Patterns

### Partial Class Structure
The main `MixScrims` class is split across **multiple partial class files** organized by concern:
- `src/Main.cs` - Core plugin lifecycle, DI setup, command registration
- `src/StateAgnostic/Main.cs` - Cross-state logic (ready checks, team management, player punishment)
- `src/StateAgnostic/Announcements.cs` - Ready status announcements, scoreboard/center HTML display
- `src/StateAgnostic/Events.cs` - Cross-state event handlers
- `src/StateAgnostic/VoteReconcile.cs` - Re-points votes and roster-driven menus after a disconnect
- `src/States/{StateName}/Main.cs` - State-specific logic (when needed)
- `src/States/{StateName}/Events.cs` - State-specific event handlers

**State Folder Structure:**

| State | Main.cs | Events.cs | Extra Files | Purpose |
|-------|---------|-----------|-------------|---------|  
| KnifeRound | ✅ | ✅ | — | Knife round logic & round end handling |
| MapChosen | ❌ | ✅ | — | Post-map-vote ready check |
| MapVoting | ✅ | ❌ | — | Vote collection & map selection |
| Match | ✅ | ✅ | `VoteKick.cs` | Active match logic, round events & votekick |
| PickingTeam | ✅ | ❌ | — | Captain team selection menus |
| Reset | ✅ | ❌ | — | Plugin state reset & cleanup |
| Surrender | ✅ | ❌ | — | Team surrender voting |
| Timeout | ✅ | ✅ | — | Pause/resume logic & timer |
| Warmup | ✅ | ✅ | `Rtv.cs` | Initial ready check, player join handling & rock the vote |

When modifying functionality, **always check if related code exists in other partial files** before adding new methods.

### State Machine Management
State transitions are managed through `MixScrimsService.SetMatchState(MatchState state)`:
```csharp
// States defined in MixScrims.Contract/MatchState.cs
mixScrimsService.SetMatchState(MatchState.MapVoting);  // native vote only - the deferred mode skips this
```
**Never modify state directly** - always use the service. State changes trigger phase transitions that execute CFG files and update game rules.

### Command Registration Pattern
Every command is a `[Command]` handler in `src/Commands/{Admin,Player}/` carrying `HelpText` (the framework default is a placeholder); only the **aliases** are config-driven. `RegisterCommands()` (`Main.cs`) registers each `MainConfig.Commands` alias with `Core.Command.RegisterCommandAlias`, skipping those of a disabled feature (`volunteer_captain`, `votekick`, `rtv` — their handlers re-check the flag), and `UnregisterCommands()` removes them in `Unload()`. An entry's `Permission` field is never read: the permission is the attribute's, `managemix` on every admin command — an *existing exception* to SwiftlyS2's dotted `plugin.scope.action` naming, and a contract, so renaming it needs approval (SwiftlyS2 docs: Commands, Permissions).

### Event Handling Pattern
`Core.Event` subscriptions are made only in `RegisterWarmupListeners()`, `RegisterMapChosenListeners()` and `RegisterStateAgnosticListeners()` (each in its folder's `Events.cs`), all called from `RegisterListeners()` in `Main.cs`, whose `Unload()` holds the matching `-=` list. Game events are `[GameEventHandler]` methods, mostly in the state's `Events.cs`; `StateAgnostic/Events.cs` also holds the `[ClientCommandHookHandler]` that takes over `jointeam`. Return `HookResult.Continue` unless blocking: `Handled` skips later hooks yet the original runs, `CancelOriginal` cancels the original, `Stop` both, and neither `Stop` nor `Handled` works in a post hook — MixScrims blocks only with `Stop`, in pre hooks and the `jointeam` hook (SwiftlyS2 docs: HookResult).

### Configuration & Localization
- **Config**: Three separate JSONC files, each bound via `IOptionsMonitor<T>` and read through the `cfg` / `mapsConfig` / `discordConfig` properties (defaults if its loader threw):
  - `config.jsonc` → `MainConfig` (section `MixScrims`) — match settings, timers, commands
  - `maps.jsonc` → `MapsConfig` (section `MapsConfig`) — map pool definitions
  - `discord_config.jsonc` → `DiscordConfig` (section `DiscordConfig`) — Discord webhook settings
- **Translations**: `en`, `lt`, `pt-BR` and `zh-CN` in `resources/translations/`, one flat, dot-separated key set — a new key goes into all four, since a missing key falls back to `en.jsonc` and, missing there too, renders as `{lang}.{key}`. Text goes through `Core.Localizer[key, args]` (server default language, `{0}` placeholders); `GetPlayerLocalizer` resolves only SwiftlyS2's player languages, never `lt` — `IMixScrims.GetLocalizedString` uses it for a connected player (SwiftlyS2 docs: Translations)
- Most edits apply live, `maps.jsonc` included. Command aliases are bound once in `RegisterCommands()` and need a plugin reload. `SuppressBuiltInMenus`, `SuppressBuiltInCenterHtml` and `PreventNotPickedPlayersFromJoiningOngoingMatch` are seeded once in `LoadMainConfig()` and deliberately never re-seeded, so a consumer's runtime override survives a config edit

### CS2 Server Control
Match phases execute **CFG files to configure game rules**, loaded from `csgo_configs/`:
```csharp
Core.Engine.ExecuteCommand("exec mixscrims/warmup.cfg");      // mp_warmuptime unlimited
Core.Engine.ExecuteCommand("exec mixscrims/knife_round.cfg");  // mp_give_player_c4 0, mp_ct_default_secondary ""
```
CFG files **must exist on CS2 server** at `csgo/cfg/mixscrims/`. Environment-specific overrides use `staging_overrides.cfg` or `production_overrides.cfg` (controlled by `cfg.TestMode`).

> **Invariant: keep phase cfgs small — a big cfg exec'd with players connected freezes the server.**
> `match_start.cfg` used to carry all ~112 match cvars. Exec'ing it at match start cost **2-4s of
> skipped simulation every single time** (9/9 matches in one session): the engine dropped 130-240
> ticks, every client logged `high frame misdelivery ... 128/0 of 815 frames dropped`, and
> `StartMatch`'s T+1.0s callback landed at T+3..T+5. The other three phase cfgs (36-41 cvars each)
> never did it. Split as of v1.11.1:
> - **`match_base.cfg`** (~87 cvars) — everything no phase cfg overrides. Exec'd **once per map**
>   by `LoadMatchBaseConfig()` (`States/Warmup/Main.cs`), called from `LoadWarmupConfig()` and
>   deduped on map name, so the cost lands while nobody is playing.
> - **`match_start.cfg`** (23 cvars) — only what `warmup.cfg` / `teampick.cfg` / `knife_round.cfg`
>   actually change and therefore has to be restored.
>
> Adding a cvar to `match_start.cfg` is only correct if a pre-match cfg sets it to a *different*
> value; otherwise it belongs in `match_base.cfg`.

> **Invariant: phase cfgs are cvars-only. Never add `mp_restartgame` to one.**
> Every round transition is driven from C# via `RestartRoundManually(callSite, RoundEndReason.GameCommencing, delay)`
> (`States/Match/Events.cs`), which routes through `CCSGameRules::TerminateRound` instead of
> `mp_restartgame`'s complete-reset branch — the confirmed SIGSEGV site. Three consequences a
> cfg-side restart used to hide, which the caller now owns:
> 1. **Score / round counter / money** are not reset by `TerminateRound`. Pair the call with
>    `ResetMatchStartState()` (match start) or an explicit money write (knife round).
> 2. **A pause issued next to the exec is cleared by the restart.** Lift the pause *before*
>    dispatching, and let `HandleRoundPrestartPreKnifeRound` re-apply it on the round that lands.
>    If `RestartRoundManually` returns `false`, re-apply the pause immediately.
> 3. **`TerminateRound` is a no-op while `WarmupPeriod` is set.** Clear `mp_warmup_pausetimer`
>    before `mp_warmup_end` in the cfg, or the restart silently never dispatches. Warmup itself
>    therefore cannot use it at all — it uses `mp_warmup_start` + `ResetWarmupState()`.
>
> `mp_restartgame` also runs `CleanUpMap()`, which deletes plugin-spawned entities (CustomHUD
> layouts).

## Development Workflows

### Common Development Tasks

**Adding a New Command:**
1. Add handler method to `src/Commands/Admin/` or `src/Commands/Player/` (one file per command), declared with `[Command]`
2. Add its aliases to `MainConfig.Commands` (see [Command Registration Pattern](#command-registration-pattern))
3. Add its translation keys to all four files in `resources/translations/`

**Adding State-Specific Behavior:**
1. Navigate to `src/States/{StateName}/`
2. Add logic to `Main.cs` (if it exists) or create `Events.cs`
3. For events, use `[GameEventHandler]` attribute
4. Put `Core.Event` subscriptions in a `Register{StateName}Listeners()` in that state's `Events.cs`, called from `RegisterListeners()` in `Main.cs`

**Modifying Ready System Display:**
- **Chat announcements**: Edit `PrintReadyAndNotReadyPlayers()` in `StateAgnostic/Announcements.cs`
- **Scoreboard**: Edit `ShowReadyAndNotReadyPlayersInScoreboard()` in same file
- **Center HTML**: Edit `DisplayReadyAndNotReadyPlayersInCenterHtml()` in same file
- **Localization**: Update keys in all four `resources/translations/` files

**Extending the Public API:**
1. Add method signature to `MixScrims.Contract/IMixScrims.cs`
2. Implement method in `MixScrims/src/Shared/MixScrimsService.cs`
3. Add internal logic to appropriate partial class file
4. Update this documentation's API section

### Building
```powershell
# Standard build
dotnet build MixScrims-SwiftlyS2.sln

# Release build for deployment
dotnet publish MixScrims/MixScrims.csproj -c Release
```
Output: `MixScrims/build/publish/MixScrims/` contains deployable plugin files.

### Versioning & Changelog — required on every shipped change

Any change that lands in the plugin **must** do both of these in the same change:

1. **Bump `PluginMetadata.Version`** in `MixScrims/src/Main.cs`.
   - **`+0.1.0`** when a feature — or a batch of features — is implemented.
   - **`+0.0.1`** when the change is bug fixes only.
   - Mixed feature + fixes counts as a feature: bump the minor.
2. **Add a matching `## [x.y.z] - YYYY-MM-DD` section** to `CHANGELOG.md`, newest
   first. Feature releases open with a one-line "what this is / who should
   update" summary; fix-only releases go straight to the bullets.
3. **If consumer plugins must change their `IMixScrims` usage, say so on its own line
   above the bullets**, leading with **`API consumers must update (contract x.y.z):`**
   and naming the action they have to take. Anything that alters how the API behaves
   qualifies, not just a changed signature — a member that starts applying a tick later,
   a new thread rule, or a changed return contract all break a consumer silently. Other
   plugin developers read the release body, and a bullet buried at the bottom is how a
   breaking change reaches them only after it breaks.
   - Name the affected members, and show a **short before/after C# snippet**. Four lines
     of code land a behavioural change far better than a sentence describing it.
   - A fenced code block is safe here: `release.yml`'s awk stops only at `^## [`.

`PluginMetadata.Version` is the single source of truth. `.github/workflows/release.yml`
reads it out of `Main.cs`, tags `v{version}`, and extracts the CHANGELOG section whose
heading matches. **It hard-fails when that section is missing, and again when the tag
already exists** — so a version bump without a changelog entry, or a changelog entry
without a bump, breaks the release rather than shipping something mislabelled.

Write the entries for a server operator deciding whether to update: what changed and
what it means in game. Not file names, method names or refactor notes.

### Project Structure for New Features
1. **State-specific logic**: Add to `src/States/{StateName}/Main.cs` or `Events.cs`
2. **Cross-state logic**: Add to `src/StateAgnostic/Main.cs`
3. **Shared utilities**: Add to `src/Shared/Helpers.cs` or create new service
4. **API contracts**: Extend `MixScrims.Contract/IMixScrims.cs` (shared with other plugins)

### Dependency Notes
- **SwiftlyS2.CS2**: `Version="*" ExcludeAssets="runtime" PrivateAssets="all"` in both projects, as the server supplies it. No `Microsoft.Extensions.*` references: `SwiftlyS2.CS2` brings them, and a pinned one fails restore with `NU1605` once SwiftlyS2 raises its own (SwiftlyS2 docs: Getting Started)
- **MixScrims.Contract**: Separate project for plugin API exposure. It builds straight into `MixScrims/resources/exports/` (its `OutputPath`), which is how the contract DLL ships. `MixScrims.csproj`'s `ProjectReference` to it sets `<Private>false</Private>`, but its `HintPath` `<Reference>` to that DLL does not, so a copy also lands beside `MixScrims.dll`, release zip included

## Project-Specific Conventions

### Player Management
Players are tracked via `IPlayer` from SwiftlyS2. **Four lifecycle stages**:
1. `readyPlayers` - Warmup ready check (`!ready` typed). **A `List<ReadyPlayer>`, not `List<IPlayer>`**: each entry carries the `Slot` + `SteamId` captured at `!ready` time, because `IPlayer.SteamID` is a live slot-indexed engine read (`CPlayer::GetSteamID` → `GetClientSteamID(slot)`) that returns 0 once the engine releases the client and throws once the slot is re-registered — unreadable exactly when the disconnect cleanup needs it. `FindReadyEntry` is the single lookup; do not reintroduce a `SafeSteamId(entry)` predicate over this list
2. `pickedCtPlayers`/`pickedTPlayers` - Captain selections during team picking
3. `playingCtPlayers`/`playingTPlayers` - Active match rosters (knife → match end)
4. `playersWaitingForPunishment` - Players queued for punishment after disconnect

These four stay `List<IPlayer>`, so **never purge them on `SafeSteamId(p) == 0`** — bots read 0 too, and that predicate emptied the pick pool of every bot on any disconnect in a TestMode lobby. Sweep on `IsPlayerConnected`, and target one leaver with `IsSamePlayer`, which falls back to the slot when the SteamID has already gone.

Lists clear at phase transitions (e.g., `readyPlayers.Clear()` in `FinalizeTeamPicking()`, just before the knife round).

`IPlayer.IsValid` requires a pawn ("has controller, is not HLTV, is connected and has pawn"), so join, disconnect, chat, menu and map-load code checks the controller instead; gameplay paths keep `IsValid` (SwiftlyS2 docs: IPlayer). Player checks go through the disposal-safe `Shared/Helpers.cs` wrappers: `IsPlayerConnected` (controller only, no pawn; bots pass — add `!IsFakeClient` where only a human will do) and `IsPlayerValid` (`IPlayer.IsValid`, pawn required), plus `SafeSteamId` / `SafePlayerId` / `IsSamePlayer` for tracked references. `SafePlayerName` is not native-safe (`IPlayer.Name` derefs the client unguarded): call it behind `IsPlayerValid`, on the game thread.

Game state (`IPlayer`, pawns, controllers, entities) is game-thread only: capture slot or SteamID before leaving the game thread, return through `Core.Scheduler.NextTick` / `NextWorldUpdate`, then re-resolve and re-validate (SwiftlyS2 docs: Thread Safety).

**Captain Selection:** Volunteers (`!volunteer_captain t/ct` if enabled) take priority, else random from ready players. Team names set to captain names unless `DisableCaptains` is true.

`AssignCaptain` is the **sole writer** of `captainCt`/`captainT`, and it mirrors each one's SteamID into `captainCtSteamId`/`captainTSteamId` for the same reason `ReadyPlayer` captures one: a departing captain's SteamID is already unreadable when `CaptainRemoved` has to name them. Keep new captain writes inside that helper or the mirror silently drifts.

The pick ladder alternates by handing the captain field straight back to `PromptCaptainToPickPlayer`, which is therefore the single place that re-validates. A captain who left is re-picked there, and a phase with no drawable captain resets — **only the first prompt has a backstop timer**, so returning early from that method strands the phase with no menu open.

**Punishment System:** When `PunishPlayerLeaves` is enabled, players who disconnect during active phases are added to `playersWaitingForPunishment`. After `WaitBeforePunishmentSeconds` (default 300s), the configured `ServerCommand` executes (e.g., `sw_ban {steamId} {duration} {reason}`). Sensitivity levels determine which match states trigger punishment.

### Timer/Scheduler Pattern
`Repeat` / `RepeatBySeconds` run their first callback immediately, so a timer that walks players or entities, writes or pays out uses `DelayAndRepeat*`, or that run lands inside `Load` or a map load. Keep each timer's `CancellationTokenSource`, `StopOnMapChange` it and `Cancel()` it in `Unload()` too, as map change does not cover unload; never `Dispose()` one (SwiftlyS2 docs: Scheduler).

**Announcement Timers:** Plugin uses repeating timers for periodic announcements:
- `playerStatusTimer` - Prints ready/not ready status to chat (interval: `cfg.ChatAnnouncementTimers.PlayersReadyStatus`, default 30s)
- `readyScoreboardTimer` - Re-applies the ready/not ready clan tag every 1s (only if `ShowReadyStatusInScoreboard` enabled)
- `playerStatusTimerCenterHtml` - Updates center HTML ready display every 1s (only if `ShowReadyStatusInCenterHtml` enabled)
- `commandRemindersTimer` - Shows command help reminders (interval: `cfg.ChatAnnouncementTimers.CommandReminders`, default 320s)
- `captainsAnnouncementsTimer` - Announces captain names (interval: `cfg.ChatAnnouncementTimers.CaptainsAnnouncements`, default 30s)

The first four are created in `StartAnnouncementTimers()`, which runs at the end of every `LoadWarmupConfig()`, the one `Load()` triggers included. They use `RepeatBySeconds`, so each fires once immediately — an *existing exception* to the `DelayAndRepeat*` rule for timers that walk players, not a pattern to copy. `captainsAnnouncementsTimer` is created in `HandleMapChosenNewMapLoad()` (`States/MapChosen/Events.cs`) with `DelayAndRepeatBySeconds`, on purpose. All five are `StopOnMapChange`d and cancelled in `Unload()`.

> **Invariant: a `MatchState` check is not a guard while a transition is in flight.**
> Several drivers defer their whole body (`DelayBySeconds` / `NextTick`) and only
> leave the current state *inside* that callback — e.g. `SwitchStartingSides` /
> `StayStartingSides` sit behind a 0.2s delay and `MatchState` stays
> `PickingStartingSide` until `StartMatch()` runs. During that window every entry
> point (chat command, built-in menu, `IMixScrims` driver, consumer menu) still
> passes its own state check, so the action can run twice. On `Switch` that swaps
> the teams straight back.
>
> When adding or editing a deferred driver, put a one-shot latch at the funnel
> every path converges on — see `startingSideCommitted` + `TryCommitStartingSide`
> in `States/KnifeRound/Main.cs`. Reset it where the state is *entered* and in
> `ResetVariables()`. Vote handlers get this for free via their per-voter
> `HashSet.Add` dedupe; map voting is intentionally re-entrant (re-voting removes
> the previous vote first) — do not latch it.

> **Invariant: the vote / pick / side handlers re-enter the game thread themselves.**
> Built-in `Core.Menu` buttons call them from `OnSelect`, which runs on the game
> thread — but the `IMixScrims` drivers call the same handlers, and a consumer may
> legitimately call `CastMapVote` from its own `Task`, where reading `IPlayer.Name`,
> `.SteamID`, `.IsValid`, `.Controller` or `.PlayerPawn` is an access violation that
> kills the host, and a managed `try/catch` cannot save it.
>
> So each handler captures `IPlayer.PlayerID` (an alias of `Slot`, a plain managed
> property — no `ThrowIfDisposed`, no native deref), `Core.Scheduler.NextTick(...)`,
> then re-resolves with `Core.PlayerManager.GetPlayer(slot)` and re-validates before
> touching anything native. A failed re-resolve drops the input and logs — the
> player left between the call and the tick. See `RegisterMapVoteOnGameThread`
> in `States/MapVoting/Main.cs` for the shape; `HandleCaptainSideChoice`,
> `HandleVoteKickVote`, `HandleSurrenderVote`, `HandleTimeoutVote` and
> `AssignPickedPlayerToTeamCt` / `...T` all follow it. `SetCtCaptain` /
> `SetTCaptain` keep the same shape although only the admin menu reaches them,
> and after the tick re-run `CanOpenCaptainPicker` and refuse the other side's
> captain: the captain page can outlive its phase, and another admin or the
> captain draw can fill the other slot in the meantime.
> **Do not "simplify" the `NextTick` away** — the reason is invisible from the
> call site.
>
> The marshal sits in the handler, not the button lambda, which is what covers
> the drivers. Cost is that every input — menu or driver — lands one tick after
> the call; see the wiki's [Drivers](https://github.com/shmitzas/MixScrims/wiki/API-Reference#drivers) rules.
>
> **The rest of `IMixScrims` is game-thread-only, and v2.8.0 says so on the
> interface.** The drivers are the exception, not the rule: every read that
> resolves a player (`GetReadyPlayers`, `GetCtCaptain`, `GetPickedCtPlayers`,
> `GetMatchScore`, `GetLocalizedString`, …) goes through a native call and is an
> access violation off-thread. Only `GetMapVoteTallies`,
> `GetVoteableMapDisplayNames` and `GetMapVoteSecondsRemaining` are safe from any
> thread — the first two snapshot by index rather than `foreach` precisely so a
> consumer reading mid-count gets a stale tally instead of "collection was
> modified". **Do not add a `foreach` or a LINQ projection to those three.**

### Logging Strategy
- `LogInformation` / `LogDebug` only inside `if (cfg.DetailedLogging)`; `LogWarning` / `LogError` never gated, so faults surface with it off. Structured placeholders (`{SteamId}`), never interpolated messages
- `DetailedLogging` is a `MainConfig` key; with it on, `SetMatchState` logs every transition with the roster counts
- *Existing exceptions* — `LogInformation` left ungated on purpose, each site's comment saying why: `SetPhaseProgressionHeld`, the drift line in `ResyncPlayingListsFromEngine`, and the console output of `!maps` / `!maplist_all`

### Team Enum Gotcha
`Team` enum: `None = 0, Spectator = 1, T = 2, CT = 3`
**Never assume numeric values** - always use enum names.

### Config Features by Category

**Display & UI:**
- `GlobalServerPrefix` - Customizable message prefix (default: `[ [darkred]MixScrims [default]]`)
- `ShowReadyStatusInChat` - Print ready status to chat (default true)
- `ShowReadyStatusInScoreboard` - Scoreboard ready/not ready prefix
- `ShowReadyStatusInCenterHtml` - Center HTML overlay (1s updates)
- `HideReadyStatusInCenterWhenReady` - Hide center HTML once all required players are ready

**Match Flow Control:**
- `SkipMapVoting` - Use current map, skip voting phase
- `SkipTeamPicking` - Random teams instead of captain selection
- `DisableCaptains` - Team voting for side selection instead of captain menu
- `AllowVolunteerCaptains` - Players can volunteer with `!volunteer_captain`

**Player Management:**
- `MinimumReadyPlayers` - Minimum to start (default 10)
- `RequireAllConnectedPlayersToBeReady` - ALL players must ready (not just minimum)
- `MoveOverflowPlayersToSpec` - Auto-move beyond 10 players to spectator
- `MovePlayersToSpecDuringTeamPicking` - Move unpicked players to spectator during team picking
- `PunishPlayerLeaves` - Punish disconnecting players (see below)
- `PreventNotPickedPlayersFromJoiningOngoingMatch` - Block non-picked players from joining
- `KickPlayersNotInMatch` - Kick players not in the active match roster

**Gameplay:**
- `FaceitLikeDamageControl` - Reflect friendly fire damage to shooter
- `Timeouts` - Number of timeouts per team (default 3)
- `TimeoutDurationSeconds` - Timeout length (default 60s)

**Team votes** (`config.jsonc` → `Surrender` / `TimeoutVote`):
- Keys: `Enabled`, `VoteTimeSeconds` (0 → `DefaultVoteTimeSeconds`), `MinimumVotesRequired`, `VoteThresholdRatio`, `AutoPassTeamSize`.
- **The ratio is of the whole team, not of the players still to answer.** `Surrender/TimeoutRequiredVotes()` feed `teamSize = *TotalEligibleVotes + 1` through the shared `ComputeVoteThreshold` and clamp to `[1, teamSize]`, because the caller's implicit yes sits in the yes count but outside the eligible count. A ratio above 1.0 would otherwise make the vote unwinnable rather than merely strict.
- Defaults reproduce the pre-config rule **on a 5-man team only**: surrender `1.0` is unanimous everywhere, but timeout `0.8` only equals the old `team - 1` at 5 (10 needs 8, not 9). `MinimumReadyPlayers` is 10, so 5v5 is the shape that matters here.
- `AutoPassTeamSize` (default 2) reproduces the old hardcoded `players.Count <= 2` shortcut; `0` always opens a ballot.

**Map Settings** (`config.jsonc`):
- `DisallowVotePreviousMaps` - Exclude N recent maps from voting
- `DefaultVoteTimeSeconds` - Map voting duration (default 30s)

**Map Pool** (`maps.jsonc` → `MapsConfig.Maps`):
- Configured separately in `maps.jsonc` as a list of `MapDetails` objects
- Each entry: `Name` (display) and `Id` (official map name or workshop item id). There is no per-entry voteable flag — the file is `.jsonc`, so commenting an entry out is how a map is taken out of rotation temporarily
- **One identifier, mirroring the SwiftlyS2 MapChooser plugin's `Map` model.** `Id` is nullable and falls back to `Name`, so `{ "Name": "de_nuke" }` is complete. `MapDetails.ResolveWorkshopId` is the one normaliser (accepts `ws:3070596702` and `3070596702`); `IsWorkshop` and `CanonicalId` hang off it, and `LoadMap` / `GetMapByName` / `GetMapByWorkshopId` / `GetRunningMap` / `GetConfiguredMapPool` all read those rather than re-deriving. There is deliberately **no legacy alias or dual-shape binder** for the superseded `MapName` / `DisplayName` / `WorkshopId` properties — carrying both shapes is what this removed. A file still written that way binds to blank entries rather than throwing, so `ReportUnusableMapEntries` logs an Error at load and on reload; do not replace that with a silent fallback.
- **`MapDetails.Label` is the map's one name** — `Name`, or `CanonicalId` for an entry carrying only an `Id`. The vote's buttons, `currentVoteMapNames`, `RegisterMapVoteByName`'s lookup, the tallies, `GetPlayerMapVote`, the three map vote events and the map announcements all use it, and `ToPoolEntry` names its `MapPoolEntry` with it, so a renderer matches a row's `Tag.Name` against `GetMapVoteTallies()`. Keying any of them on `Name` again blanks every Id-only entry and pools their votes onto the first one. An entry with neither has an empty `Label` and a null `ToPoolEntry`. Two entries sharing a `Label` (ignoring case, like the lookup) still resolve to the first: `ReportDuplicateMapLabels` warns about them at load and on reload, next to `ReportUnusableMapEntries`, and matching is deliberately left as is.
- **`GetRunningMap` is the only way to resolve the loaded map to its entry**, and both `GetMapsToVote` (current-map exclusion) and `StartMatch` (`playedMaps` history) go through it. It tries `IEngineService.WorkshopId` before `GlobalVars.MapName` because the engine names a workshop map by an internal name no `Name` / `Id` / `CanonicalId` carries, and reports a stock map's workshop id as blank or `"0"`. Matching on the name alone silently no-ops on every workshop map.
- `LoadMap` issues `nextlevel {canonical}` **before** `host_workshop_map` / `changelevel`. `nextlevel` is a server-wide convar any plugin or the built-in end-of-match vote can leave set, and a stale value overrides the change issued after it — see the comment at that call site.

**Vote Kick** (`config.jsonc` → `VoteKick`):
- `VoteKick.Enabled` - Enable/disable vote kick feature (default true)
- `VoteKick.VoteKickTime` - Voting window in seconds (default 30)

**Announcement Timers:**
- `ChatAnnouncementTimers.PlayersReadyStatus` - Ready status chat interval (default 30s)
- `ChatAnnouncementTimers.CaptainsAnnouncements` - Captain announcement interval (default 30s)
- `ChatAnnouncementTimers.CommandReminders` - Command help interval (default 320s)
- `CommandRemindersLocalization` - List of localization keys shown in command reminder messages (default: `["timeout", "ready", "invite", "rtv"]`)

**Environment:**
- `TestMode` - Loads `staging_overrides.cfg` (bots, lower reqs), sets PluginState to Staging
- `DetailedLogging` - Verbose debug logs
- `SuppressBuiltInMenus` (v2.0.0) - Skip every built-in `Core.Menu` open site so a consumer plugin can render its own UI. Opt-in (default false). Runtime override via `IMixScrims.SetBuiltInMenusSuppressed`.
- `SuppressBuiltInCenterHtml` (v2.0.0) - Skip every `SendCenterHTML` broadcast. Same opt-in pattern.

**Player Leave Punishment:**
- `PunishPlayerLeaves` - Enable/disable punishment system
- `PlayerLeavePunishment.Sensitivity` - Which states trigger punishment:
  - `0` = Match/Timeout only (lenient)
  - `1` = + KnifeRound/PickingStartingSide (moderate)
  - `2` = + PickingTeam (strict)
- `PlayerLeavePunishment.ServerCommand` - Server command with placeholders (e.g., `sw_ban {steamId} {duration} {reason}`)
- `PlayerLeavePunishment.BanDurationMinutes` - Ban length (default 15)
- `PlayerLeavePunishment.BanReason` - Reason shown to player
- `PlayerLeavePunishment.WaitBeforePunishmentSeconds` - Grace period before punishment (default 300s)

## Key Files Reference

**Core Components:**
- [MixScrims/src/Main.cs](MixScrims/src/Main.cs) - Plugin entry point, DI, lifecycle, command registration. Holds `PluginMetadata.Version`, the single source of truth for the release tag and the matching `CHANGELOG.md` section
- [MixScrims/src/StateAgnostic/Main.cs](MixScrims/src/StateAgnostic/Main.cs) - Ready system, team logic, player punishment, timers
- [MixScrims/src/StateAgnostic/Announcements.cs](MixScrims/src/StateAgnostic/Announcements.cs) - Ready announcements, scoreboard/center HTML display
- [MixScrims/src/StateAgnostic/Events.cs](MixScrims/src/StateAgnostic/Events.cs) - Cross-state event handlers
- [MixScrims/src/Shared/MainConfig.cs](MixScrims/src/Shared/MainConfig.cs) - Main config model (match settings, commands, punishment, timers)
- [MixScrims/src/Shared/MapsConfig.cs](MixScrims/src/Shared/MapsConfig.cs) - Maps config model (map pool, loaded from `maps.jsonc`)
- [MixScrims/src/Shared/DiscordConfig.cs](MixScrims/src/Shared/DiscordConfig.cs) - Discord webhook config model (loaded from `discord_config.jsonc`)
- [MixScrims/src/Shared/MixScrimsService.cs](MixScrims/src/Shared/MixScrimsService.cs) - API service implementation
- [MixScrims/src/Shared/Helpers.cs](MixScrims/src/Shared/Helpers.cs) - Utility functions

**Contract API:**
- [MixScrims.Contract/IMixScrims.cs](MixScrims.Contract/IMixScrims.cs) - Public API interface (contract 2.11.0; the comment in `MixScrims.Contract.csproj` lists what each version added on top of the v1.x method surface)
- [MixScrims.Contract/VoteKickCastEventArgs.cs](MixScrims.Contract/VoteKickCastEventArgs.cs) - Payload record for the `VoteKickCast` event (only event with >3 payload fields)
- [MixScrims.Contract/MatchState.cs](MixScrims.Contract/MatchState.cs) - Match state enum (`Ended`, `KnifeRound`, `MapChosen`, `MapLoading`, `MapVoting`, `Match`, `PickingStartingSide`, `PickingTeam`, `Timeout`, `Reset`, `Warmup`)
- [MixScrims.Contract/PluginState.cs](MixScrims.Contract/PluginState.cs) - Plugin state enum (Staging/Production)
- [MixScrims.Contract/MapPoolEntry.cs](MixScrims.Contract/MapPoolEntry.cs) - `GetConfiguredMapPool()` record (`Name`, `Id`, derived `IsWorkshop`)
- [MixScrims.Contract/MixScrims.Contract.csproj](MixScrims.Contract/MixScrims.Contract.csproj) - Now references `SwiftlyS2.CS2` (`ExcludeAssets="runtime" PrivateAssets="all"`) so the contract can expose `SwiftlyS2.Shared.Players.Team` directly. Assembly version pinned at `2.11.0`.

**Commands:**
- [MixScrims/src/Commands/Admin/](MixScrims/src/Commands/Admin/) - Admin command handlers (one file per command: Captain, ForceReady, ForceUnready, Map, MaplistAll, Maps, Mix, MixReset, MixStart)
- [MixScrims/src/Commands/Player/](MixScrims/src/Commands/Player/) - Player command handlers (one file per command: Invite, Ready, Revote, Rtv, Stay, Surrender, Switch, Timeout, Unready, VolunteerCaptain, VoteKick)

**Localization:**
- [MixScrims/resources/translations/](MixScrims/resources/translations/) - `en`, `lt`, `pt-BR` and `zh-CN` `.jsonc` files, all with the same key set

**Release:**
- [CHANGELOG.md](CHANGELOG.md) - Operator-facing release notes; needs a `## [x.y.z]` section per version (see Versioning & Changelog)
- [.github/workflows/release.yml](.github/workflows/release.yml) - Reads the version out of `Main.cs`, tags, and extracts the matching changelog section. Only runs on `[release]` in the commit message or a manual dispatch

**Docs:**
- [docs/testing-guide.md](docs/testing-guide.md) - Manual test plan, one section per phase and feature. Operator docs are the wiki; the README mirrors its Home page

## Available Commands

Aliases are the `config.jsonc` defaults.

**Admin Commands** (require `managemix` permission):
- `!mix` - Open the match control panel (`mixscrims.control`); no default alias
- `!mix_reset` / `!reset` - Reset plugin state to warmup
- `!mix_start` / `!start` - Force start match
- `!forceready` / `!fr` - Force all players ready
- `!forceunready` / `!fur` - Force all players unready
- `!captain <t/ct>` / `!cap` / `!capt` - Pick that side's captain from a player menu (team arg optional when `SuppressBuiltInMenus` is on — the bare form raises `CaptainMenuRequested` with a null side)
- `!map <mapname>` / `!changemap` - Change to specific map
- `!maps` / `!maplist` - List voteable maps
- `!maplist_all` / `!allmaps` / `!maps_all` - List all configured maps

**Player Commands:**
- `!ready` / `!r` - Mark yourself ready
- `!unready` / `!u` / `!ur` - Mark yourself not ready
- `!revote` / `!rv` - Change map vote
- `!rtv` / `!rockthevote` - Vote in warmup to open a map vote (if `Rtv.Enabled`, default off)
- `!timeout` / `!pause` - Vote for team timeout
- `!surrender` / `!gg` - Vote to surrender
- `!invite` / `!inv` - Send Discord invite
- `!stay` / `!st` - Stay on current side (knife winner)
- `!switch` / `!swap` - Switch sides (knife winner)
- `!volunteer_captain <t/ct>` / `!volcap` / `!selfcapt` - Volunteer as captain (if `AllowVolunteerCaptains` enabled; team arg optional when `SuppressBuiltInMenus` is on)
- `!votekick <name>` / `!vk` - Vote to kick a player (if `VoteKick.Enabled`, during match)

## Integration Points

### Shared API Pattern
This plugin exposes `IMixScrims` for other plugins via Swiftly's shared interface system:
```csharp
// Provider (this plugin)
interfaceManager.AddSharedInterface<IMixScrims, MixScrimsService>("MixScrims.API", mixScrimsService);
```
Consumers bind `"MixScrims.API"` as a **soft** dependency. Without `MixScrims.Contract.dll`, any method naming `IMixScrims` — even a `TryGetSharedInterface<IMixScrims>` call or an `IMixScrims?` field read — throws `FileNotFoundException` when JIT-compiled, in the caller's frame and past its try/catch, and SwiftlyS2 stops every plugin with `Hosting failed to start`. Hold the API as `object?` plus a `volatile bool`, probe `HasSharedInterface("MixScrims.API")` inside the try/catch, and name the type only in `[MethodImpl(MethodImplOptions.NoInlining)]` methods reached after it, `Unload()`'s `-=` included. Reference the contract with `<Private>false</Private>` + `<ExcludeAssets>runtime</ExcludeAssets>` and never ship a copy: two copies are two type identities, and the cast fails (SwiftlyS2 docs: Shared API).

**API Methods** (v2.0.0 — 39 v1.x methods preserved + events + snapshot queries + suppression toggles + config getters):

- **v1.x preserved** — everything below stays working for existing consumers.
- **v2 events** — `MatchStateChanged`, `PluginStateChanged`, `PlayerReadyChanged`, `CaptainAssigned`, `CaptainRemoved`, `TeamPickingStarted`, `PlayerPickedForTeam`, `MapVotingStarted`, `MapVoteCast`, `MapVotingEnded`, `KnifeRoundStarted`, `KnifeRoundWon`, `PickingStartingSideStarted`, `StartingSideChosen`, `TimeoutStarted`, `TimeoutTick`, `TimeoutEnded`, `TimeoutVoteStarted`, `TimeoutVoteCast`, `TimeoutVoteResult`, `SurrenderVoteStarted`, `SurrenderVoteCast`, `SurrenderVoteResult`, `VoteKickStarted`, `VoteKickCast`, `VoteKickResult`, `MatchEnded`. Only `VoteKickCast` uses a payload record (`VoteKickCastEventArgs`).
- **Events are raised synchronously on whatever thread performed the mutation, which is not guaranteed to be the game thread.** The three vote families (`TimeoutVote*`, `SurrenderVote*`, `VoteKick*`) are the only ones raised straight out of a player chat command (`!timeout` / `!surrender` / `!votekick`); everything else comes from a state transition, a scheduler callback or a game-event hook, which are on it. `SafeInvoke` swallows whatever a subscriber throws, so a consumer that opens a menu without marshalling loses that surface **silently** — which is how one consumer's surrender ballot *and* its Yes/No tally both went missing while the chat progress kept printing (MixScrims' own `PrintMessageToPlayer` wraps `NextTick`, so chat survives the same hop). Do not "simplify" a consumer's game-thread marshal away; it costs nothing when the call is already on the game thread.
- **`*VoteStarted` is raised only once a ballot will actually open** — below the no-players bail, below the `AutoPassTeamSize` shortcut, and below the `*TotalEligibleVotes` assignment. The first two guarantee every started event has a matching `*VoteResult` (otherwise a consumer's ballots stay open with nothing to close them); the third is what makes `GetSurrenderVoteTally().Eligible` already final when the caller's implicit `*VoteCast` lands on the next line, instead of reporting `1/1` and latching a 100% tally for the whole vote.
- **v2 snapshot queries** — `GetReadyPlayers`, `IsPlayerReady`, `GetMinimumReadyPlayers`, `GetRequireAllConnectedPlayersToBeReady`, `GetCtCaptain`, `GetTCaptain`, `GetCtTeamName`, `GetTTeamName`, `GetMatchScore`, `GetMapVoteTallies`, `GetVoteableMapDisplayNames`, `GetMapVoteSecondsRemaining`, `GetPlayerMapVote`, `GetActivePickingTeam`, `GetUnpickedPlayers`, `GetCurrentPickIndex`, `GetActiveTimeoutRemainingSeconds`, `GetActiveTimeoutTeam`, `GetRemainingTimeoutsCt`, `GetRemainingTimeoutsT`, `GetVoteKickTargetCt`, `GetVoteKickTargetT`, `GetVoteKickTallyCt`, `GetVoteKickTallyT`, `GetActiveSurrenderVoteTeam`, `GetSurrenderVoteTally`, `GetLocalizedString`.
- **v2 built-in presentation suppression** — config keys `SuppressBuiltInMenus` + `SuppressBuiltInCenterHtml`, runtime overrides `SetBuiltInMenusSuppressed` / `SetBuiltInCenterHtmlSuppressed` / `AreBuiltInMenusSuppressed` / `IsBuiltInCenterHtmlSuppressed`. Config seeded at load; runtime setters override until unload.
- **v2 config value getters** — `GetCaptainsEnabled`, `GetSkipTeamPickingEnabled`, `GetSkipMapVotingEnabled`, `GetAllowVolunteerCaptainsEnabled`, `GetTimeoutDurationSeconds`, `GetTotalTimeoutsPerTeam`, `GetDefaultVoteTimeSeconds`.
- **v2.1 match flow drivers** — `CastMapVote`, `CastTimeoutVote`, `CastSurrenderVote`, `CastVoteKickVote`, `PickPlayerForTeam`, `VolunteerAsCaptain`. Guarded pass-throughs in `MixScrimsService` to `RegisterMapVoteByName` / `HandleTimeoutVote` / `HandleSurrenderVote` / `HandleVoteKickVote` / `AssignPickedPlayerToTeamCt|T` / `TryVolunteerCaptain`. Every rejection logs Warning and no-ops — never throw back into a consumer callback, never re-implement handler logic in the service layer.
- **v2.1 menu request events** — `CaptainMenuRequested` / `VolunteerCaptainMenuRequested` (payload: requester SteamID64, `Team?` side). Fired from `Commands/Admin/Captain.cs` and `Commands/Player/VolunteerCaptain.cs` **only when `suppressBuiltInMenus` is true**, after all permission / state / arg validation. Under suppression both commands also accept a bare arg-less form (`side = null`) and stop acting themselves; with suppression off behaviour is byte-for-byte unchanged.
- **v2.8 flow control** — `SetPhaseProgressionHeld` / `IsPhaseProgressionHeld` plus `SetNextPickingTeam` / `GetNextPickingTeam`. The hold flag gates five sites only: the early return in `CheckReadyPlayersToStart`, the early return in `HandleRoundEndOnKnifeRound`, the branch in `CompleteTeamPicking`, the post-match reset in `HandleMatchEnd`, and the post-surrender reset in `Surrender()`. It has no config key on purpose — a server with no consumer loaded would never leave warmup. `SetNextPickingTeam` writes `nextPickingTeamOverride`, a sentinel `int` rather than a `Team?` so a cross-thread set cannot tear; `ConsumeNextPickingTeamOverride` swaps it out at the coin toss, which is why **every** entry into `StartTeamPickingPhase` honours it and a captain disconnect cannot re-roll a pick order the consumer already announced. One-shot by design: a consumer that dies without clearing it costs one biased toss, not every toss. Anything but CT / T (including `Team.None`) is rejected as a no-op and logged — `null` is the only spelling of "clear".
- **v2.10 menu renderer reads** — `GetPickOrder`, `GetPickTimeoutSeconds`, `GetPickSecondsRemaining`, `GetPickedCtPlayerSlots` / `GetPickedTPlayerSlots`, `GetKnifeRoundWinner`, `GetStartingSideSecondsRemaining`, `GetStartingSideVoteTally`, `GetActiveTimeoutVoteTeam`, `GetTimeoutVoteTally`, `GetTimeoutVoteSecondsRemaining`, `GetTimeoutVoteCaller`, `GetSurrenderVoteSecondsRemaining`, `GetSurrenderVoteCaller`, `GetVoteKickSecondsRemaining(Team)`, `GetVoteKickCaller(Team)`, `IsNewPlayerJoiningPrevented`. All game-thread only. Each deadline and caller is written **before** its `*VoteStarted` raise, and the knife-round winner, side deadline and `startingSideCommitted` reset before `PickingStartingSide`'s `MatchStateChanged`, so a handler reading them sees the new vote; `pickOrderMade` lives exactly as long as the picked rosters (cleared in `FinalizeTeamPicking` and `ResetVariables`), and `GetPickOrder` projects the rest from the strict CT/T alternation, from the *other* team while `pickTurnPassPending` is set: `PlayerPickedForTeam` is raised before the turn passes, while `activePickingTeam` still names the picker. `GetPickSecondsRemaining` reads the deadline only while `pickTimeoutTimer` is uncancelled, because `StopOnMapChange` kills the timer without clearing it. `GetStartingSideVoteTally` reads `knifeRoundWinner`, not `sideVoteWinnerTeam`, because the latter is written after `KnifeRoundWon`.
- **v2.11** — `GetKnifeRoundEnabled()` reads `KnifeRoundEnabled` (`PickingTeam/Main.cs`), the predicate `CompleteTeamPicking` branches on, so a consumer's phase list cannot drift from the flow; a live config read like the v2 config getters. v2.11 also starts raising `CaptainAssignedBySlot` / `CaptainRemovedBySlot`, declared in v2.9 but never raised (see `AssignCaptain` below), and names every map in the map vote members by `MapDetails.Label` (see Map Pool above).
- **State Management**: `GetCurrentMatchState()`, `SetMatchState()`, `GetCurrentPluginState()`, `SetPluginState()`
- **Team Names**: `SetCounterTerroristsTeamName()`, `SetTerroristsTeamName()`
- **Phase Control**: `StartWarmup()`, `StartMapVoting()`, `StartDeferredMapVote(int)`, `EndDeferredMapVote()`, `StartTeamPicking()`, `StartKnifeRound()`, `StartMatch()`, `CancelMatch()`
- **Timeout/Surrender**: `StartTimeoutCt()`, `StartTimeoutT()`, `StopTimeout()`, `SurrenderCt()`, `SurrenderT()`
- **Map Control**: `ChangeMap(string mapName = "", string workshopId = "")`
- **Ready System**: `ForceAllPlayersToReady()`, `ForceAllPlayersToUnready()`
- **Picked Players**: `GetPickedCtPlayers()`, `GetPickedTPlayers()`, `AddPlayerToPickedCtPlayers(steamId)`, `AddPlayerToPickedTPlayers(steamId)`, `RemovePlayerFromPickedCtPlayers(steamId)`, `RemovePlayerFromPickedTPlayers(steamId)` — **raw list manipulation only**; they do NOT move players or advance the picking phase. `PickPlayerForTeam` is the driver for that.
- **Playing Players**: `GetPlayingCtPlayers()`, `GetPlayingTPlayers()`, `AddPlayerToPlayingCtPlayers(steamId)`, `AddPlayerToPlayingTPlayers(steamId)`, `RemovePlayerFromPlayingCtPlayers(steamId)`, `RemovePlayerFromPlayingTPlayers(steamId)` — same raw-list caveat. The two getters drop bots (SteamID `0`); `GetPlayingCtPlayerSlots()` / `GetPlayingTPlayerSlots()` are the slot-keyed pair that counts them, and there is no slot-keyed mutator, so only a human can be moved between rosters.
- **Pick seal**: `IsTeamPickingFinalized()` — the latch `FinalizeTeamPicking` sets. The only signal a held pick ladder has ended, because neither exit raises an event and both picked-roster counts exclude bots.
- **Punishment System**: `GetPlayersWaitingForPunishment(ulong steamId)`, `AddPlayerToWaitingForPunishmentList(steamId)`, `RemovePlayerFromWaitingForPunishmentList(steamId)`
- **Captain Management**: `SetCtCaptain(steamId)`, `SetTCaptain(steamId)`
- **Player Control**: `KickNotPlayingPlayers(reason)`, `KickNotPickedPlayers(reason)`, `PreventNewPlayersJoining(bool)`

**v2.0.0 event firing chokepoints** (for maintainers touching the state machine — every mutation site should keep firing the matching event):

- `MixScrimsService.SetMatchState` — fires `MatchStateChanged` on non-no-op transitions.
- `MixScrimsService.SetPluginState` — fires `PluginStateChanged` on non-no-op transitions.
- `AddPlayerToReadyList` / `RemovePlayerFromReadyList` (`StateAgnostic/Main.cs`) — fires `PlayerReadyChanged`. Mass helpers (`ForceReadyAllPlayers` / `ForceUnreadyAllPlayers`) delegate here, so the event fires once per affected player without extra plumbing. The removal reports the roster entry's **captured** SteamID, so a consumer gets a real id to forget even when the leaver's own reference no longer reads one.
- `AssignCaptain(Team, IPlayer?)` (`Shared/Helpers.cs`) — the single field-write chokepoint for `captainCt` / `captainT`. Fires `CaptainRemoved` and `CaptainRemovedBySlot` for the outgoing captain, then `CaptainAssigned` and `CaptainAssignedBySlot` for the incoming one. The slot pair includes bots and skips only a re-assignment of the same `IPlayer` — SwiftlyS2 keeps one per connection — so a reconnect into another slot fires it even where the same SteamID silences the SteamID pair. Every `captainCt = ...` / `captainT = ...` assignment across the plugin routes through this helper.
- `StartTeamPickingPhase` (`PickingTeam/Main.cs`) — fires `TeamPickingStarted` after the coin toss, which `ConsumeNextPickingTeamOverride` can pre-empt (see v2.8 flow control above). The consume sits at the toss rather than at phase entry, so the abort paths above it — no captains drawn, `SkipTeamPicking`, `DisableCaptains` — leave a pending override for the next real ladder instead of burning it. Captains' implicit self-picks fire `PlayerPickedForTeam` with `pickIndex = 1` and `pickIndex = 2`. Every exit from picking goes through `CompleteTeamPicking` — including `SkipTeamPickingPhase` — which seals the rosters via `FinalizeTeamPicking` and then starts the knife round, unless phase progression is held, in which case it seals and stops. It is the one place that decides whether a knife round runs; calling `StartKnifeRound` from a new site bypasses that. **The held branch still seals** — `StartMatch` kicks every human outside the *playing* rosters, so a consumer calling it against unsealed ones would empty the server.
- `AssignPickedPlayerToTeamCt` / `AssignPickedPlayerToTeamT` — fires `PlayerPickedForTeam` and increments `currentPickIndex`. Both resolve the pick through `ResolvePickTarget`, which keys on the **slot** when the caller supplies one and only falls back to the display name otherwise: two players can share a name, and name lookup handed both of their buttons to whichever one `GetPlayerByName` listed first. Both also defer the mutation a tick (`IMixScrims` drivers can call them off-thread) and so re-run `CanApplyPickOnGameThread` immediately before it — state, whose turn it is, and a slot-keyed duplicate check. **That re-check is also what keeps `CompleteTeamPicking` single-entry**: both sites that schedule it null `activePickingTeam` first, so a second body queued in the same tick is rejected before it can reach the threshold test and arm a second `StartKnifeRound` chain. A rejection logs and returns — it must never re-prompt, which would hand the turn back to the wrong team.
- `StartMapVotingPhase`, `RegisterMapVoteByName`, `AnnouncePickedMap` (`MapVoting/Main.cs`) — fires the three map vote events. The votable map list + deadline are cached in `currentVoteMapNames` + `mapVoteDeadline` for snapshot reads.
  - **Two modes share one implementation.** `StartMapVotingPhase` and `StartDeferredMapVotePhase` both delegate to `StartMapVotingCore(deferred, voteSeconds)`. Deferred skips `SetMatchState(MapVoting)`, skips the `announcement.state_changed.map_voting` line (no phase changed, and the caller frames it), and at the deadline `AnnouncePickedMap` takes an early branch that announces the winner and raises `MapVotingEnded` but changes no state and loads no map. Everything else — ballot, menu, per-cast tally, joiner enfranchisement, disconnect withdrawal — is the same code. `deferredMapVoteActive` is **assigned** `= deferred` rather than only set, so a native vote started over a deferred one supersedes it.
  - **`MapVoteIsOpen` (`MatchState == MapVoting || deferredMapVoteActive`) is the guard every vote-path site must use**, never a bare state comparison: `Revote.cs`, `MixScrimsService.CastMapVote`, the `ScheduleMapVoteForJoiner` call site in `StateAgnostic/Events.cs`, its retry body, and `HandlePlayerDisconnectMapVote`. The four remaining `MatchState.MapVoting` comparisons (`Events.cs` ×3, `StateAgnostic/Main.cs` ×1) are team-join / spectator placement for *pre-match* states and must **not** be widened — during a deferred vote the match is live and a joiner has to be handled as a match joiner.
  - **`mapVoteEpoch` is what makes an early close safe.** Every open and every close bumps it; the deadline callback captures it and returns when it no longer matches. Cancelling the scheduler token alone cannot cover the close paths, and without this `EndDeferredMapVoteNow` would be followed by the deadline announcing a second winner. Mirrors `pickPhaseEpoch`.
  - **A mid-vote joiner is enfranchised by `ScheduleMapVoteForJoiner`, called from `HandleClientPutInServer`** — `StartMapVotingPhase` only opens the vote for players connected at the time, and nothing else reopens it. It is scheduled rather than opened inline because the connect hook is the call stack that crashed the host, and it retries at 2 / 5 / 10 s because `IsPlayerValid` (which `DisplayMapVotingMenu` gates on, and without which `Core.Menu` drops the session on its next tick) demands a pawn the joiner does not have yet. `mapVotePendingJoiners` is what stops a later retry reopening a vote the player already answered — cleared at both voting boundaries. It routes through `DisplayMapVotingMenu`, so the suppressed path raises `MapVoteMenuRequested` and both backends are covered by one call site. The late vote needs no other change: `CastMapVote`'s guard is on the **map name** being up for vote, never on the voter being in an electorate, and the vote has no quorum.
- `StartKnifeRound`, `PromptWinnerTCaptainoChoseStartingSide`, `SwitchStartingSides` / `StayStartingSides` (`KnifeRound/Main.cs`) — fires `KnifeRoundStarted` / `KnifeRoundWon` / `PickingStartingSideStarted` / `StartingSideChosen`. `PickingStartingSideStarted` is intentionally suppressed when `DisableCaptains` is true.
- `StartTimeout`, `EndTimeout`, `BroadcastRemainingTimeoutTime` (`Timeout/Main.cs`) — fires `TimeoutStarted` / `TimeoutTick` / `TimeoutEnded`. Snapshot fields `activeTimeoutTeam` + `activeTimeoutRemainingSeconds` mirror the per-tick counter for consumers.
- Timeout / Surrender / VoteKick vote flows fire `*VoteStarted`, `*VoteCast` (including the caller's implicit YES seed), and `*VoteResult`.
- `ReconcileVotesAfterDisconnect` (`StateAgnostic/VoteReconcile.cs`) — last call in `HandleDisconnectedPlayer`, and the only place any vote or roster-driven menu is re-pointed at the roster a disconnect leaves behind. Seven branches, each individually try/caught so one throwing surface can't strand the rest; it runs last because resolving a vote can end the round, queue a timeout or kick someone.
  - **`HandleDisconnectedPlayer` itself runs every step through `RunDisconnectCleanupStep`, for the same reason.** The steps clean up independent state, so one throw must not abort the rest — an abort leaves the leaver in rosters, votes and menus for the remainder of the match. The historical aborts were `RemovePlayerFromReadyList` and `PunishOnLeave`, which read `player.Name` / `player.SteamID` raw; both now use the `Safe*` helpers. **`player.Slot` / `.PlayerID` were never part of this** — they are plain auto-properties on SwiftlyS2's `Player` with no `ThrowIfDisposed` and no native call, so they cannot throw on a disposed reference. Any comment claiming otherwise is stale.
  - **Ready list** — the step calls `RemovePlayerFromReadyList(player, true, bypassStateCheck: true)`. Both halves are load-bearing. It is **not** gated on `SafeSteamId(player) != 0` (the gate it carried until 1.12.1): that is the one value the engine stops serving at disconnect, so the gate skipped exactly the references it existed for and left the leaver counted as ready. And `bypassStateCheck` is required because the command-path state gate only admits `Warmup` / `MapChosen`, while `readyPlayers` is still populated through `MapVoting`, `MapLoading` and `PickingTeam` — a leaver in those phases was never purged at all. Lookup goes through `FindReadyEntry`, which keys on the captured SteamID and falls back to object identity, never to the slot (by disconnect time the slot can belong to the next connection).
  - **Surrender / timeout / vote kick** — the electorate is re-sized as "votes already cast + team members who can still answer", **recomputed, never decremented**: `SafeSteamId` reads 0 off a disposed reference, so a decrement keyed on the leaver's SteamID no-ops exactly when it is needed, and recomputing is also what keeps the count right when the *caller* is the one leaving. It then re-runs `TryResolve*VoteEarly` / the vote-kick pass check, so a vote the disconnect just settled closes now rather than at timer expiry. A vote kick whose target leaves exits through `VoteKickResult(team, false)` — never inline, every exit must raise its `*VoteResult`.
  - **Map vote** (`HandlePlayerDisconnectMapVote`) — withdraws the leaver's vote (`Votes` and `VotedBy` together, matching the revote path). `VotedBy` holds player **slots**, so a vote left behind makes the next connection into that slot read as a revote in `RegisterMapVoteByName` and silently decrement a map it never chose. The map vote itself cannot hang — it closes on a fixed `DefaultVoteTimeSeconds` timer with no quorum.
  - **Starting-side vote** (`HandlePlayerDisconnectSideVote`, `DisableCaptains` only) — delegates to `TryCloseTeamSideVote` in `KnifeRound/Main.cs`, which is also what `HandleCaptainSideChoice` calls, so the purge and the quorum rule exist once. It drops `sideVotes` entries whose slot is no longer a live human on the winning team and closes the vote when the remainder have all answered. Ghost votes count toward both the quorum **and** the Switch/Stay tally, so leaving one in lets a departed player decide the side.
  - **Team pick menu** (`HandlePlayerDisconnectTeamPickMenu`) — rebuilds the open menu via `PromptCaptainToPickPlayer(captain, team, excludeSlot)` when the leaver was one of its options, tracked in `openPickMenuPoolSlots`. The leaver is excluded explicitly because the disconnect event can still read them as valid. This is also the only thing that reaches the empty-pool `CompleteTeamPicking()` escape without a captain click. The pick menu's only timeout is `PickTimeoutSeconds` (`ArmPickTimeout`, one per turn); at `0` an AFK captain still stalls the phase indefinitely.
  - **The three vote electorate conventions differ on purpose — do not unify them.** Surrender and timeout store the team *minus the caller*, whose implicit yes is already in the tally, so both `SurrenderRequiredVotes()` and `TimeoutRequiredVotes()` add the 1 back to get the team size before applying their configured ratio. Vote kick stores the team *minus the target*, caller included, and compares the yes count straight against it.
- `GetSurrenderVoteTally().Eligible` returns `SurrenderRequiredVotes()`, **not** the stored `surrenderTotalEligibleVotes`. That field excludes the caller while `Yes` / `Cast` both carry their implicit yes, so a consumer using it as a denominator reached 100% a whole vote early (one consumer's HUD read `3/3 · 100%` on a 4-man team still needing one more). `GetVoteKickTallyCt/T().Eligible` already includes its caller and needs no adjustment.
- `HandleMatchEnd` (`Match/Events.cs`) — fires `MatchEnded(winner, ctScore, tScore)` synchronously (BEFORE the 10s post-match delayed callback) using `Core.Game.MatchData.CTScoreTotal` / `TerroristScoreTotal`. Winner is derived from the higher score; equal scores yield `Team.None`. Then sets `MatchState.Ended` — the only site that assigns it. `Ended` must stay out of that callback's `MapLoading` / `MapChosen` bail list, which is what lets the reset it schedules still run.
- `Surrender()` (`Surrender/Main.cs`) sends the match down CS2's own surrender path (`mp_warmup_end` → `TerminateRound(CTsSurrender | TerroristsSurrender)` → `GoToIntermission`), which is what raises `cs_win_panel_match` and therefore `MatchEnded`. Its own 10s `ResetPluginState` is then skipped when progression is held **and** the state has moved to `Ended` / `MapLoading` / `MapChosen` — both halves matter: the hold alone would strand a knife-round surrender (`HandleMatchEnd` ignores anything but `Match`, so no driver was ever signalled), and testing for `Ended` alone would miss the driver having already staged its level change. Without the gate, MixScrims and the driver tear the match down at once and `warmup.cfg` execs in front of the loading screen.

**Built-in presentation suppression gates** (never remove — consumers set `suppressBuiltInMenus` / `suppressBuiltInCenterHtml` to render their own UI):

- 14 menu sites gate on `suppressBuiltInMenus` before the built-in menu's `Open`: `Commands/Admin/Captain.cs` (the command + the slot rows' reopen), `Commands/Admin/Mix.cs` (`!mix` + the captains / change-map / map-pool submenu factories, which return null to cancel), `States/KnifeRound/Main.cs` (winner CT + winner T + DisableCaptains team-vote), `States/MapVoting/Main.cs` (`DisplayMapVotingMenu`), `States/PickingTeam/Main.cs` (`PromptCaptainToPickPlayer`), `States/Surrender/Main.cs`, `States/Timeout/Main.cs`, `States/Match/VoteKick.cs`. `Commands/Admin/Captain.cs` early-returns on the suppressed branch (raising `CaptainMenuRequested`) rather than building a menu it would discard; `!mix` has no request event and answers `command.invalid_state`.
- 6 CenterHTML sites gate on `if (!suppressBuiltInCenterHtml)` (early return where the method has nothing else to do, per-call gate where the surrounding code still runs): `StateAgnostic/Announcements.cs` (`DisplayReadyAndNotReadyPlayersInCenterHtml`), `States/Timeout/Main.cs` (`BroadcastRemainingTimeoutTime`), `States/Match/VoteKick.cs` (`SendVoteKickProgressCenterHtml`), `States/Surrender/Main.cs` (both CT + T success paths, one gate per team).

**Menu row data is a renderer contract** (the full table is the wiki's [Menus](https://github.com/shmitzas/MixScrims/wiki/Menus#for-plugin-authors) page). A server can route MixScrims' menus to another renderer plugin by menu id, which then draws each row from its component `Id` and `Tag` plus the `IMixScrims` reads above, never from label text. So menu ids, the control panel's component ids, the captain page's `slot-ct` / `slot-t` rows and every row's `Tag` type are as binding as an interface member: change one and a renderer silently draws the wrong thing. The two `mixscrims.*` menus with no close key (`team-pick`, `knife-side-pick`) are why `!mix` refuses while one is open — opening a menu replaces the player's current one.

Every menu a phase waits on — map vote, team pick, starting side, timeout, surrender, vote kick — is built through `TryBuildMenu` (`Shared/Helpers.cs`), which logs one Warning naming the menu id and returns null. SwiftlyS2's `IMenuBuilder.Build()` throws `InvalidOperationException` when `menus.jsonc` routes the id to a renderer nobody registered, and a throw there used to skip the timer armed after it, stalling the phase until `!mix_reset`. Keep each phase's timer reachable after a failed build. Team pick, starting side, timeout, surrender and vote kick open through `TryOpenMenu`, which logs a failed open as a Warning naming the menu id. The map vote opens through `DisplayMapVotingMenu` instead, which logs a failed open at Error; after a failed build it, `!revote` and the joiner retries find no menu and log that only under `DetailedLogging`, since the build's Warning already covers the vote. The admin-only menus (`captain-pick`, `control`, `change-map`, `map-pool`) arm nothing and still build directly, so MixScrims logs nothing for them: SwiftlyS2 logs the exception, from the command (`!captain`, `!mix`) or from the menu click (the captain page's slot rows, `!mix`'s submenus). Row labels are `menu.*` translations, never literals.

The control panel's rows call the commands' own bodies (`ForceMatchStartByAdmin`, `ResetMixByAdmin`, `ForceReadyByAdmin`, `ForceUnreadyByAdmin`, `ChangeMapByAdmin`, the captain page) and share their state predicates (`IsForceStartState`, `IsForceReadyState`, `IsCaptainPickerState`) for the rows' enabled state, so a row cannot drift from its command. They carry no permission check of their own: the panel's authority is `!mix`'s, so a `command_overrides.jsonc` entry for one of those commands does not reach its row. `kick-spectators` is enabled only once picking has sealed playing rosters holding a human: `KickNotPlayingPlayers` keeps roster SteamIDs and every bot reads 0, so bot-only or empty rosters kick every human. The row passes the pressing admin's SteamID to the internal `KickNotPlayingPlayers(reason, sparedSteamId)` overload, so it never kicks that admin; the public member is unchanged. `hold` switches on only in `Warmup` / `MapChosen` / `KnifeRound`, where releasing lets the match carry on, and switches off only a hold the panel set: `SetHoldFromPanel` marks its own in the internal `phaseProgressionHeldByPanel`, and the public `SetPhaseProgressionHeld` clears that flag on every call, so a plugin's hold, or a plugin re-setting the panel's, shows ✔ greyed out and stays that plugin's to release — it drives the phases it holds back. `SetHoldFromPanel` repeats the check because a click can land on a row not yet redrawn after a plugin's release, and applies a release a tick after the click, checking `phaseProgressionHeldByPanel` once more then. A release in `Warmup` / `MapChosen` runs `CheckReadyPlayersToStart` in that tick, and a held knife round replays until a round ends unheld. Nothing else touches the flag, so the panel can still release its hold after `!mix_reset`. That release and the `start` and `force-ready` rows (`deferred: true`) act a tick after the click, which runs the checks, and re-check the state then (`ForceReadyByAdmin` re-runs whole): `MenuInputRouter` picks the click sound from `IsEnabled` after the handler returns, so a phase change inside the click, or a release greying `hold` outside its three phases, would play Fail on success. `!mix_start` and `!forceready` themselves act at once. A hold that reaches `CompleteTeamPicking` or the post-match reset parks the match until `!mix_reset`, which leaves the hold on, and releasing re-runs neither: the post-match path is an inline lambda in `HandleMatchEnd`, and `Ended` reads the same while its 10 s timer is pending as after a held skip. Do not make `SetPhaseProgressionHeld(false)` itself start phases, as consumers that hold progression drive them themselves. The `status` header overrides `NeedsRedraw` to rebuild its text once a second: a plain `TextComponent` runs `TextProvider` every tick and, with `Overflow.None`, never redraws for new text. The two toggles (`LiveToggle`) override it too, writing the live value straight into the session's `MenuValueState<bool>` and also redrawing when their enabled state changes, as a plugin re-setting the panel's hold greys `hold` without changing its value: `DefaultValueProvider` seeds a session only once, `SetValue` would fire `OnChanged` and re-apply the value, and a component renderer registered for `ToggleComponent` replaces `Render`.

### Discord Webhooks
Optional Discord notifications via `DiscordService.cs` — sends rich embed messages to configured webhooks when players use `!invite`. Configured in `discord_config.jsonc` (`DiscordConfig` section): `EnableDiscordInvites`, `DiscordInviteDelayMinutes`, and a list of `Invites` (each with `WebhookUrl`, `Username`, `AvatarUrl`, `Content`, and an `Embed` with title/description/color/fields).

## Testing & Debugging

**Quick Test Setup:**
```csharp
// In config.jsonc
"MinimumReadyPlayers": 4,  // Lower for bot testing
"DetailedLogging": true,    // Verbose state transitions
"TestMode": true            // Loads staging_overrides.cfg with bots
```

**Console Commands:**
```
bot_add_ct; bot_add_ct; bot_add_t; bot_add_t  // Add 4 bots for testing
```

**Key Test Scenarios:** Default flow (all features), `SkipMapVoting`, `SkipTeamPicking`, `DisableCaptains`, edge cases (player disconnects during picking, odd player counts). See [docs/testing-guide.md](docs/testing-guide.md) for comprehensive scenarios.

## Common Pitfalls

1. **Forgetting partial class scope** - Methods may already exist in other partial files
2. **Direct state modification** - Always use `mixScrimsService.SetMatchState()`
3. **Config-only aliases** - A command's aliases come only from its `MainConfig.Commands` entry, whose `Permission` field is never read
4. **CFG file deployment** - Changes to `.cfg` files require manual server deployment
5. **Raw reads on roster entries** - They can be disposed `IPlayer` references; read them through `SafeSteamId` / `SafePlayerId` / `IsSamePlayer` (see [Player Management](#player-management))
6. **Side selection modes** - Captain mode (`DisableCaptains: false`) shows menu to winner captain; team mode (`DisableCaptains: true`) requires majority vote from winning team
