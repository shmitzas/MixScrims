# Changelog

Notable changes to MixScrims, newest first.

<!-- Release notes are taken from the section matching PluginMetadata.Version in
     MixScrims/src/Main.cs, so every release needs a "## [x.y.z]" heading here. -->

## [1.13.0] - 2026-11-18

Adds an admin control panel, and lets plugins that draw MixScrims' menus their own way draw
every one of them properly. Worth updating for `!mix` alone; required if you run such a plugin.

- New `!mix` admin command (`managemix`) opens **Match control**: the current phase and ready
  count, then start the match now, hold automatic phase changes, reset to warmup, force
  everyone ready or unready, captains, block late joiners, kick spectators, change map and the
  map pool. Each row runs its command with the same checks and replies. A row greys out only
  where its command cannot run at all — the wrong phase, or captains turned off — so other
  refusals, such as too few players, still answer in chat. Kick spectators, which has no
  command, greys out until the teams are sealed with a human player on them, and never kicks
  you. Hold switches on only in warmup, the second ready-up and the knife round, and off
  anywhere if it was switched on from the panel: a hold a plugin set shows greyed out, and
  only that plugin releases it. Off in warmup or the second ready-up, the match moves on at
  once if enough players are ready; in the knife round, at the next round end. A hold still on
  10 s after the match ends keeps it ended until you reset to warmup, and stays on after the
  reset. Both switches show changes another admin or a plugin makes while the panel is open.
  The rows answer to `!mix`'s permission, not to their own command's: a
  `configs/command_overrides.jsonc` entry that restricts `sw_mix_start`, `sw_mix_reset` or
  `sw_map` does not reach its row, so restrict `sw_mix` as tightly, or every admin who can open
  the panel can still use those rows.
- The captain menu now opens with both captain slots on top, showing who holds each. Pick a
  slot, then the player — one menu sets either side. `!captain ct` / `!captain t` still open it
  on that side.
- Fixed `!captain` making the wrong player captain when two players share a name.
- Fixed a captain menu left open making one player captain of both teams, or changing a
  captain after team picking had begun. A click now checks the phase again and refuses the
  other team's captain, whoever set them meanwhile — another admin or the automatic draw.
- The Yes / No and Switch / Stay menu buttons, the side vote's confirmation, and the reply
  when nobody can be made captain are now translated. If you keep your own translation files,
  add the new keys `menu.vote.yes`, `menu.vote.no`, `menu.side_picking.switch`,
  `menu.side_picking.stay`, `error.captain.no_candidates` and `error.captain.already_other_side`.
- A `maps.jsonc` entry with an `Id` but no `Name` now shows its `Id` in the map vote and in
  chat instead of a blank. Its votes now count for it: before, every such map's votes went to
  the first such map in the file. The console now also warns when two entries are shown under
  the same name, since a vote for either counts for the first.
- A menu MixScrims cannot open — such as one `configs/menus/menus.jsonc` routes to a renderer
  no installed plugin provides — no longer stalls the match until `!mix_reset`. The map vote,
  team picking, the captainless side vote and every timeout, surrender and vote kick vote now
  still run to their timers, and the console warns which menu failed.
- Plugins that draw MixScrims' menus can now tell what every row means — the map behind each map
  vote row, the player behind each pick and captain row, Stay or Switch, Yes or No, and which
  team a vote kick is for — and can read the pick order and timer, the side-choice timer and
  team vote, each vote's caller and time left, and whether a knife round follows team picking
  (contract 2.11.0, additions only). Their captain views now also update when a captain
  changes, bots included: MixScrims had never sent the slot-based captain updates.

## [1.12.3] - 2026-11-01

Requires **SwiftlyS2 1.5.0 or newer**.

- The built-in menus (side pick, team pick, map vote, captain, surrender, timeout and
  vote-kick) moved to SwiftlyS2's new menu system and look slightly different. Their keys
  now come from `configs/menus/menus.jsonc`: with its defaults Shift moves **up** and F
  moves **down** — the reverse of the old menus — while E still selects and Tab still
  closes.

## [1.12.2] - 2026-10-23

- Fixed the surrender and timeout vote menus never opening on servers that render the
  plugin's UI through another plugin — only the chat progress line showed, and the live
  Yes/No tally was missing with it.
- Surrender vote progress no longer starts at 100%. The 1.11.7 fix only covered half of
  this; the vote now reports its own size before anything reads it.
- A surrender or timeout that passes without a ballot no longer leaves other plugins'
  vote menus stuck open.
- Surrender and timeout vote rules are now configurable, through the new `Surrender` and
  `TimeoutVote` sections in `config.jsonc`: `Enabled`, `VoteTimeSeconds`,
  `MinimumVotesRequired`, `VoteThresholdRatio` and `AutoPassTeamSize`. The threshold is a
  fraction of the team, so `0.6` lets 3 of 5 surrender instead of needing all 5. Defaults
  keep current behaviour on a 5v5 — surrender stays unanimous, timeout everyone-but-one.
- The match no longer resets twice after a surrender on servers where another plugin owns
  the post-match flow, which ran warmup's config in front of the map change.
- Removed brackets for ready/not ready clan tags [Issue #69](https://github.com/shmitzas/MixScrims/issues/69)

## [1.12.1] - 2026-10-17

Must update to this version in order to avoid random crashes.

- Fixed the server being able to crash when a player disconnected.
- Fixed team picking freezing for good when a captain left. The turn passed to a captain
  who was no longer on the server, no pick menu could open, and nothing ever took over -
  the mix sat on one captain until an admin reset it by hand. Other plugins and panels are
  now told when a captain leaves, so their pick menus no longer point at an empty slot.
- A captain leaving during team picking now **resets the mix** by default. Set
  `ResetOnCaptainLeave` to `false` in `config.jsonc` to draw a replacement captain and
  carry on instead, which is the previous behaviour.
- Added a pick timer. A captain who goes AFK mid-pick is warned, then has a player chosen
  for them at random, so the mix no longer sits forever waiting on someone who stopped
  clicking. `PickTimeoutSeconds`, default 90 seconds, set to `0` to switch it off.
- Fixed a string of leftovers when someone disconnected: a `!ready` that kept counting
  toward the start threshold, a player left on their team's roster, a rock-the-vote
  ballot, the forced-spectator list, and `PunishPlayerLeaves` letting the leaver escape
  the ban entirely. Bots were also wiped from the pick pool on test servers.
- `AutoResetOnLeave.MinimumPlayersRequired` now defaults to 10 instead of 0. Servers
  upgrading keep whatever is in their `config.jsonc`, and the server console now warns on
  startup when the feature is enabled but the value is left at 0, where it can never
  trigger.

## [1.12.0] - 2026-10-10

Must update to this version in order to avoid random crashes.

## API consumers must update (contract 2.9.0).

- This API change also improved async <> main-thread safety. Check [documentation](https://github.com/shmitzas/MixScrims/wiki/API-Reference#thread-affinity) to find what needs to be updated for all plugins that use MixScrimsAPI.

## New maps.jsonc config style - matches [MapChooser](https://github.com/SwiftlyS2-Plugins/MapChooser)

Example new config:
```jsonc
{
  "MapsConfig": {
    "Maps": [
      {
        "Name": "Mirage",
        "Id": "de_mirage"
      },
      {
        "Name": "Workshop Map",
        "Id": "3375020"
      },
      ...
    ]
  }
}
```

## Full summary:

- Fixed a server crash when clicking any in-game menu button — map voting was the
  common one, but every other menu could trigger it too.
- Fixed two team picks landing in the same instant both being applied, which could
  put a player on the wrong side or end the draft with lopsided teams.
- Map changes no longer load the wrong map when another plugin, an admin or the
  game's own end-of-match vote has already queued a next map.
- Map entries are one name and one ID instead of three fields. The ID may be an
  official map name, a workshop ID, or `ws:` plus a workshop ID, and omitting it
  falls back to the name. `IsWorkshopMap` and `CanBeVoted` are gone — `maps.jsonc`
  takes comments, so commenting an entry out is how a map leaves rotation now.
  A leftover `CanBeVoted` is ignored, so a map you had excluded from voting is back
  in the vote until you comment it out. The two are not equivalent: a commented-out
  entry is also not loadable with `!map`, where `CanBeVoted: false` still was.
- Only the knife round's winning captain can decide the starting side, matching what
  `!stay` / `!switch` already enforced.
- `!mix_start` now starts the match itself instead of launching a knife round first.
- New `SkipKnifeRoundWhenPickingAndCaptainsDisabled` (off by default) starts the
  match straight after teams are assigned. Applies only with `DisableCaptains` and
  `SkipTeamPicking` both on, and gives up the whole-team starting-side vote.
- Changing map after a match now comes up in warmup, where `!ready` and RTV work
  again, instead of carrying the finished match's state across.
- `ChangeMapAfterMatch(map)` does the same for a consumer driving its own post-match
  flow, without players being dropped into warmup on the map about to be discarded.
  `ChangeMap()` is unchanged.
- The team-pick menu now opens on the round the pick phase restarts into, so captains
  pick once everyone has respawned on their new sides.
- Players who connect while map voting is running now get the vote menu.
- A disconnect no longer abandons its own cleanup half-way, so leavers are reliably
  removed from rosters, the ready list, open votes and pick menus.
- A map vote abandoned before it finishes no longer changes the map on its own.
- Map votes no longer offer the map currently being played, workshop maps included. A
  one-map pool still offers that map, because the alternative is an empty vote.
- `DisallowVotePreviousMaps` now also keeps played workshop maps out of later votes.
- `StartDeferredMapVote(seconds)` runs the usual ballot and menu without handing the
  match over to the voting phase; the winner is announced but not loaded, and the
  caller keeps the result. `EndDeferredMapVote()` closes a running one early.
- `SetServerWideVoteKick(true)` puts `!votekick` to every human on the server instead
  of one team, and lets it run in any state bar a map load or the post-match teardown.
  Off by default — vote kick is otherwise unchanged.
- A server-wide vote kick passes on the same threshold `!rtv` uses instead of requiring
  unanimity. Bots neither vote nor count towards it, and it closes early once the
  remaining ballots cannot reach the threshold.
- The ready-count centre HUD and the ready-status chat announcements now stop when the
  knife round starts, as they already did on every other way out of warmup.

## [1.11.7] - 2026-10-08

- Votes no longer hang when a player leaves mid-vote. Surrender, timeout and vote
  kick re-count who is still on the team and close as soon as the rest have decided
  it — a unanimous surrender used to sit open until the timer ran out, then announce
  itself as failed.
- A vote kick ends immediately when its target disconnects.
- The starting-side vote closes once the remaining winners have answered, and votes
  left behind by players who already left no longer count toward the result.
- Leaving during map voting now withdraws your vote; the next player to connect used
  to inherit it.
- The team pick menu is rebuilt when a player it lists disconnects, so captains can
  no longer click a name that is already gone. If nobody is left to pick, the knife
  round starts instead of stalling.
- Two players with the same name can no longer be picked as the same person, which
  left the other unpickable for the rest of the draft.
- Surrender vote progress now shows the correct total in replacement menus — it read
  100% one vote before the team had agreed.

## [1.11.6] - 2026-10-07

Must update to this version in order to avoid random crashes.

- Fixed a server crash on team changes — reconnects, spectator moves and the
  halftime side swap could all trigger it. The plugin was reading player names
  out of game memory that had already been torn down.
- Servers running with `DetailedLogging` enabled were the most exposed, but one
  path could crash with it off too.

## [1.11.5] - 2026-10-06

Scoreboard tag fixes. Worth updating if you use ready tags or captains.

- `[READY]` / `[NOT READY]` tags stay visible now — VIP, guild and rank tags from
  other plugins were overwriting them within seconds of being set.
- Players sitting on the team-select screen now get a `[NOT READY]` tag.
- Ready tags keep updating after a map vote, not just during warmup.
- `[Captain]` tags no longer linger into a live match.

## [1.11.4] - 2026-09-26

- Knife round no longer freezes the match when both remaining players stay alive
  (for example when someone runs the round timer down on purpose).
- Side pick menu now closes on match start even if the captain never picked a side.
- Smoother VoteKick handling when a vote fails.
