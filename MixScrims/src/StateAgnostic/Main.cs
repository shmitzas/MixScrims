using Microsoft.Extensions.Logging;
using MixScrims.Contract;
using SwiftlyS2.Shared.Players;
using SwiftlyS2.Shared.ProtobufDefinitions;
using SwiftlyS2.Shared.SteamAPI;

namespace MixScrims;

/// <summary>
/// A ready-roster entry whose identity is captured at <c>!ready</c> time, because
/// <see cref="IPlayer.SteamID"/> is a live slot-indexed engine read that returns 0 once the
/// client is released - unreadable exactly when the disconnect cleanup needs it.
/// </summary>
internal sealed record ReadyPlayer(IPlayer Player, int Slot, ulong SteamId);

public sealed partial class MixScrims
{
    internal CancellationTokenSource? playerStatusTimer;
    internal CancellationTokenSource? playerStatusTimerCenterHtml;
    internal CancellationTokenSource? readyScoreboardTimer;
    internal CancellationTokenSource? commandRemindersTimer;
    internal CancellationTokenSource? captainsAnnouncementsTimer;
    internal CancellationTokenSource? autoResetOnLeaveTimer;

    internal readonly List<ReadyPlayer> readyPlayers = [];
    internal readonly HashSet<int> freshlyJoinedPlayers = [];
    internal readonly HashSet<int> recentlyDisconnectedPlayers = [];
    internal Team previousAutoJoinedTeam = Team.None;
    internal bool canPlayerBeRespawned = true;
    internal bool isMovingPlayersToTeams = false;
    internal bool preventNotPickedPlayersFromJoiningOngoingMatch = false;
    internal DateTime lastDiscordInviteSentAt = DateTime.MinValue;
    internal HashSet<ulong> playersWaitingForPunishment = [];
    internal readonly Dictionary<ulong, CancellationTokenSource> _punishmentTimers = [];
    internal bool resetMixOnFirstJoin = false;

    // Last identity seen on a slot while its client was live. Bounded by the server's slot
    // count and overwritten on reuse; see RememberPlayerIdentity for why it exists.
    private readonly Dictionary<int, (ulong SteamId, string Name)> lastKnownIdentities = [];

    /// <summary>
    /// Records a slot's identity so the disconnect cleanup has one: by then
    /// <see cref="IPlayer.SteamID"/> reads 0 and <see cref="IPlayer.Name"/> derefs a freed client.
    /// </summary>
    internal void RememberPlayerIdentity(IPlayer? player)
    {
        if (!IsPlayerConnected(player)) return;
        RememberPlayerIdentity(SafePlayerId(player), SafeSteamId(player), SafePlayerName(player));
    }

    internal void RememberPlayerIdentity(int slot, ulong steamId, string? name)
    {
        if (slot < 0) return;
        // Bots all read 0, so an entry keyed on it would be shared; the slot still carries a name.
        if (steamId == 0 && string.IsNullOrEmpty(name)) return;

        var existing = lastKnownIdentities.TryGetValue(slot, out var prev) ? prev : default;
        lastKnownIdentities[slot] = (
            steamId != 0 ? steamId : existing.SteamId,
            !string.IsNullOrEmpty(name) ? name : existing.Name ?? string.Empty);
    }

    internal (ulong SteamId, string? Name) RecallPlayerIdentity(int slot)
    {
        if (slot >= 0 && lastKnownIdentities.TryGetValue(slot, out var known))
            return (known.SteamId, string.IsNullOrEmpty(known.Name) ? null : known.Name);
        return (0UL, null);
    }

    // Set to true when warmup cvars may have drifted from mixscrims/warmup.cfg (external
    // map change while state was Warmup, plugin startup / explicit reset). Consumed by
    // HandleClientPutInServer during Warmup to re-exec warmup.cfg on the next join;
    // cleared by LoadWarmupConfig() as soon as the config is scheduled. Replaces the
    // previous "humanCount <= 1" heuristic in HandleClientPutInServer, which fired on
    // every 1→2 join because the joining player is not yet in the player list at that
    // hook — teleporting existing warmup players back to spawn on every connect.
    internal bool warmupCvarsDirty = false;

    // State to restore after a MapLoading transition completes. Captured at the moment
    // LoadSelectedMap is invoked so manual map changes during Warmup/MapChosen/etc. don't
    // unconditionally promote the match to MapChosen on the subsequent OnMapLoad.
    internal MatchState? stateBeforeMapLoading = null;

    // Set true when the upcoming map load is driven by the match flow (vote -> MapChosen).
    // Overrides stateBeforeMapLoading so the post-load state is always MapChosen, preventing
    // the warmup ready loop from looping back into MapVoting on the new map.
    internal bool mapLoadedFromMatchFlow = false;

    // SteamIDs of players that must be forced to spectator during the current active match.
    // Team-cap enforcement is otherwise physics-only (see HandleActiveMatchJoin +
    // HandleEventPlayerTeamPost), but CS2's engine can silently restore a reconnecting client
    // onto their previous team at a timing the plugin cannot always intercept. This dedup set
    // + the retry chain in ScheduleForceToSpectator guarantee the player lands on Spectator
    // even if the restore happens across multiple ticks.
    internal readonly HashSet<ulong> forcedToSpectator = [];

    /// <summary>
    /// Marks a player as must-be-spectator for the remainder of this active match and schedules
    /// multiple forced team moves to Spectator. The engine may auto-place a reconnecting client
    /// onto their previous team at a timing we can't predict, so we retry at several delays
    /// and stop as soon as the player is confirmed on Spectator.
    /// </summary>
    internal void ScheduleForceToSpectator(IPlayer player, string reasonKey = "error.team.slot_unavailable")
    {
        var steamId = player.SteamID;

        // Dedup: if a schedule is already in flight for this SteamID, skip.
        if (!forcedToSpectator.Add(steamId))
        {
            if (cfg.DetailedLogging)
                logger.LogInformation("ScheduleForceToSpectator: Already scheduled for SteamID {SteamId}, skipping duplicate.", steamId);
            return;
        }

        if (cfg.DetailedLogging)
            logger.LogInformation("ScheduleForceToSpectator: Scheduling forced-spectator retries for SteamID {SteamId}.", steamId);

        var initialSlot = player.Slot;
        bool informed = false;

        void AttemptMove(float delaySeconds)
        {
            var token = Core.Scheduler.DelayBySeconds(delaySeconds, async () =>
            {
                try
                {
                    // If someone else already cleared the flag (e.g. disconnect / reset / success), exit.
                    if (!forcedToSpectator.Contains(steamId))
                        return;

                    // Stop retrying if the match state is no longer active.
                    var state = mixScrimsService.GetCurrentMatchState();
                    if (state == MatchState.Warmup || state == MatchState.MapVoting || state == MatchState.MapChosen
                        || state == MatchState.PickingTeam || state == MatchState.MapLoading || state == MatchState.Reset
                        || state == MatchState.Ended)
                    {
                        forcedToSpectator.Remove(steamId);
                        return;
                    }

                    var live = Core.PlayerManager.GetPlayer(initialSlot);
                    if (live == null || !live.IsValid || live.SteamID != steamId)
                    {
                        // Try to locate by SteamID as a fallback - player may have reconnected to a new slot.
                        live = GetPlayerBySteamId(steamId);
                    }
                    if (live == null || !live.IsValid)
                        return;

                    var currentTeam = (Team)live.Controller.TeamNum;
                    if (currentTeam == Team.T || currentTeam == Team.CT)
                    {
                        if (cfg.DetailedLogging)
                            logger.LogInformation("ScheduleForceToSpectator: Moving {PlayerName} (SteamID {SteamId}) from {Team} to Spectator.", live.Name, steamId, currentTeam);

                        isMovingPlayersToTeams = true;
                        try
                        {
                            await live.SwitchTeamAsync(Team.Spectator);
                        }
                        finally
                        {
                            var resetFlagToken = Core.Scheduler.DelayBySeconds(1, () => isMovingPlayersToTeams = false);
                            Core.Scheduler.StopOnMapChange(resetFlagToken);
                        }

                        if (!informed)
                        {
                            PrintMessageToPlayer(live, Core.Localizer[reasonKey]);
                            informed = true;
                        }
                    }
                    else if (currentTeam == Team.Spectator || currentTeam == Team.None)
                    {
                        // Target state reached — player is on Spectator and untracked. Clear the flag
                        // so the player is not stuck: they can still legitimately claim a free slot
                        // later through normal validation.
                        forcedToSpectator.Remove(steamId);
                        if (cfg.DetailedLogging)
                            logger.LogInformation("ScheduleForceToSpectator: SteamID {SteamId} confirmed on Spectator, clearing flag.", steamId);
                    }
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "ScheduleForceToSpectator retry (delay {DelaySeconds}s, steamId {SteamId}) threw; swallowing to protect the process.", delaySeconds, steamId);
                }
            });
            Core.Scheduler.StopOnMapChange(token);
        }

        // Retry several times to cover engine timing variations for reconnects / initial placements.
        AttemptMove(0.5f);
        AttemptMove(2f);
        AttemptMove(5f);
        AttemptMove(10f);
    }

    internal void StartAnnouncementTimers()
    {
        // Cancel any existing timers first to prevent duplicates
        playerStatusTimer?.Cancel();
        playerStatusTimerCenterHtml?.Cancel();
        readyScoreboardTimer?.Cancel();
        commandRemindersTimer?.Cancel();

        // Players ready status
        playerStatusTimer = Core.Scheduler.RepeatBySeconds(
            periodSeconds: cfg.ChatAnnouncementTimers.PlayersReadyStatus,
            task: PrintReadyAndNotReadyPlayers
        );
        Core.Scheduler.StopOnMapChange(playerStatusTimer);

        // 1 s, not ChatAnnouncementTimers.PlayersReadyStatus: the tag must be re-asserted faster
        // than VipCore and K4-Guilds blank Controller.Clan. Task self-gates on match state.
        if (cfg.ShowReadyStatusInScoreboard)
        {
            readyScoreboardTimer = Core.Scheduler.RepeatBySeconds(
                periodSeconds: 1,
                task: ShowReadyAndNotReadyPlayersInScoreboard
            );
            Core.Scheduler.StopOnMapChange(readyScoreboardTimer);
        }

        // Player ready status center html
        if (cfg.ShowReadyStatusInCenterHtml)
        {
            playerStatusTimerCenterHtml = Core.Scheduler.RepeatBySeconds(
                periodSeconds: 1,
                task: () => DisplayReadyAndNotReadyPlayersInCenterHtml(1000)
            );
            Core.Scheduler.StopOnMapChange(playerStatusTimerCenterHtml);
        }

        // Command reminders
        commandRemindersTimer = Core.Scheduler.RepeatBySeconds(
            periodSeconds: cfg.ChatAnnouncementTimers.CommandReminders,
            task: PrintCommandReminders
        );
        Core.Scheduler.StopOnMapChange(commandRemindersTimer);
    }

    /// <summary>
    /// Checks whether the required number of players are ready to begin the next phase of the match, and advances the
    /// match state if conditions are met.
    /// </summary>
    internal void CheckReadyPlayersToStart()
    {
        var effectiveReady = GetEffectiveReadyCount();
        var required = GetNumberOfPlayersRequiredToStart();

        if (cfg.DetailedLogging)
            logger.LogInformation("CheckReadyPlayersToStart: readyPlayers={ReadyCount} (effective={Effective}) | Required={Required}", readyPlayers.Count, effectiveReady, required);

        if (phaseProgressionHeld)
        {
            if (cfg.DetailedLogging)
                logger.LogInformation("CheckReadyPlayersToStart: phase progression is held; not advancing.");
            return;
        }

        var matchState = mixScrimsService.GetCurrentMatchState();

        if (matchState == MatchState.Warmup && effectiveReady >= required)
        {
            if (cfg.DetailedLogging)
                logger.LogInformation("CheckReadyPlayersToStart: Starting Map Voting Phase");

            if (cfg.SkipMapVoting)
            {
                if (cfg.DetailedLogging)
                    logger.LogInformation("CheckReadyPlayersToStart: Skipping Map Voting Phase, using current map");
                
                mixScrimsService.SetMatchState(MatchState.MapChosen);
                StartTeamPickingPhase();
                return;
            }
            
            if (cfg.DetailedLogging)
                logger.LogInformation("CheckReadyPlayersToStart: Starting Map Voting Phase");
            StartMapVotingPhase();
        }

        if (matchState == MatchState.MapChosen && effectiveReady >= required)
        {
            if (cfg.DetailedLogging)
                logger.LogInformation("CheckReadyPlayersToStart: Starting Team Picking Phase");
            StartTeamPickingPhase();
        }
    }
    
    /// <summary>
    /// Adds the specified player to the ready list if the match is in a state that allows players to become ready.
    /// </summary>
    internal void AddPlayerToReadyList(IPlayer player, bool announce = false)
    {
        // In TestMode bots are implicitly ready via GetEffectiveReadyCount(); never insert them
        // into the readyPlayers list because every bot shares SteamID 0 and would collapse the
        // dedup check onto a single slot.
        if (cfg.TestMode && IsBot(player))
        {
            if (cfg.DetailedLogging)
                logger.LogInformation("AddPlayerToReadyList: skipping bot in TestMode (implicitly ready).");
            return;
        }

        var name = player.Name ?? $"#{player.PlayerID}";
        if (cfg.DetailedLogging)
            logger.LogInformation("AddPlayerToReadyList: called for {Player}", name);

        var matchState = mixScrimsService.GetCurrentMatchState();

        if (matchState == MatchState.Warmup || matchState == MatchState.MapChosen)
        {
            var sid = player.SteamID;
            if (readyPlayers.Any(e => e.SteamId == sid))
            {
                if (announce)
                {
                    PrintMessageToPlayer(player, Core.Localizer["command.ready.already_ready"]);
                }
                return;
            }

            readyPlayers.Add(new ReadyPlayer(player, player.Slot, sid));
            mixScrimsService.RaisePlayerReadyChanged(sid, true);
            if (announce)
            {
                PrintMessageToAllPlayers(Core.Localizer["command.ready", name]);
            }
            CheckReadyPlayersToStart();

            if (cfg.ShowReadyStatusInScoreboard)
                SetPlayerReadyStatusInScoreboard(player, true);
        }
        else
        {
            PrintMessageToPlayer(player, Core.Localizer["command.invalid_state", "ready"]);
        }
    }

    /// <summary>
    /// The roster entry for <paramref name="player"/>, or null when they are not ready. Object
    /// identity is the fallback key: by disconnect time the slot can belong to the next connection.
    /// </summary>
    internal ReadyPlayer? FindReadyEntry(IPlayer? player)
    {
        if (player == null) return null;

        var sid = SafeSteamId(player);
        return sid != 0
            ? readyPlayers.FirstOrDefault(e => e.SteamId == sid)
            : readyPlayers.FirstOrDefault(e => ReferenceEquals(e.Player, player));
    }

    /// <summary>
    /// Removes the specified player from the ready list, optionally announcing the change.
    /// </summary>
    /// <param name="bypassStateCheck">Set by the disconnect cleanup: a leaver must be purged from
    /// every phase, not only the two where <c>!unready</c> is a legal command.</param>
    /// <param name="knownName">Name captured while the client was live. Reading
    /// <see cref="IPlayer.Name"/> off a released client is a SIGSEGV, not an exception.</param>
    internal void RemovePlayerFromReadyList(IPlayer player, bool announce = false, bool bypassStateCheck = false, string? knownName = null)
    {
        var name = knownName ?? (IsPlayerConnected(player) ? SafePlayerName(player) : "<gone>");
        if (cfg.DetailedLogging)
            logger.LogInformation("RemovePlayerFromReadyList: called for {Player}", name);

        var matchState = mixScrimsService.GetCurrentMatchState();

        if (bypassStateCheck || matchState == MatchState.Warmup || matchState == MatchState.MapChosen)
        {
            var existing = FindReadyEntry(player);

            if (existing == null)
            {
                if (announce)
                {
                    PrintMessageToPlayer(player, Core.Localizer["command.unready.already_unready"]);
                }
                return;
            }

            if (announce)
            {
                PrintMessageToAllPlayers(Core.Localizer["command.unready", name]);
            }
            readyPlayers.Remove(existing);
            mixScrimsService.RaisePlayerReadyChanged(existing.SteamId, false);
            CheckReadyPlayersToStart();

            if (cfg.ShowReadyStatusInScoreboard)
                SetPlayerReadyStatusInScoreboard(player, false);
        }
        else
        {
            PrintMessageToPlayer(player, Core.Localizer["command.invalid_state", "unready"]);
        }
    }

    /// <summary>
    /// Initiates the process of loading the specified map and updates the match state accordingly.
    /// </summary>
    internal void LoadSelectedMap(MapDetails map)
    {
		if (cfg.DetailedLogging)
			logger.LogInformation("LoadSelectedMap: Loading map {Map}", map.CanonicalId);

        var matchState = mixScrimsService.GetCurrentMatchState();

        if (matchState == MatchState.MapLoading)
        {
            ScheduleMapLoadingAnnouncement(map);
            return;
        }

        // Remember the state we are coming from so HandleMapChosenNewMapLoad can restore it.
        // MapVoting flow sets state to MapChosen before invoking LoadSelectedMap, so MapChosen
        // is captured there. Manual !map during Warmup captures Warmup, etc.
        stateBeforeMapLoading = matchState;

        var loadMapToken = Core.Scheduler.DelayBySeconds(5, () => LoadMap(map));
        Core.Scheduler.StopOnMapChange(loadMapToken);

        mixScrimsService.SetMatchState(MatchState.MapLoading);
        PrintMessageToAllPlayers(Core.Localizer["announcement.map.changing", map.Label]);
        ScheduleMapLoadingAnnouncement(map);
    }

    /// <summary>
    /// Loads the specified map into the game engine, switching the current level to the provided map.
    /// </summary>
    internal void LoadMap(MapDetails map)
    {
        // Guard against null engine: this is the actual map-switch command issuer and runs
        // during the most dangerous window of a transition. A second concurrent caller can
        // have already torn the engine down between scheduling and firing.
        if (Core.Engine is not { } engine)
        {
            logger.LogWarning("LoadMap: Core.Engine unavailable; skipping map switch to {Map}.", map.CanonicalId);
            return;
        }

        var canonical = map.CanonicalId;
        if (string.IsNullOrWhiteSpace(canonical))
        {
            logger.LogError("LoadMap: entry '{Map}' carries neither a name nor an id; skipping map switch.", map.Name);
            return;
        }

		if (cfg.DetailedLogging)
			logger.LogInformation("LoadMap: Executing map change to {Map}", canonical);

        // `nextlevel` is a server-wide convar any plugin, admin or the built-in end-of-match
        // vote can leave populated, and a stale value overrides the change issued right after
        // it. Overwriting it is what makes the command below the one that lands.
        engine.ExecuteCommand($"nextlevel {canonical}");
        engine.ExecuteCommand(map.IsWorkshop ? $"host_workshop_map {canonical}" : $"changelevel {canonical}");
    }

    /// <summary>
    /// Announces the change, then resets the match and switches level together once the announcement has been up for <paramref name="announceSeconds"/>.
    /// </summary>
    internal void LoadMapAfterMatch(MapDetails map, int announceSeconds)
    {
        if (cfg.DetailedLogging)
            logger.LogInformation("LoadMapAfterMatch: announcing {Map}, switching level in {Seconds}s", map.CanonicalId, announceSeconds);

        // Warmup, not the phase being left: HandleMapChosenNewMapLoad restores this value.
        stateBeforeMapLoading = MatchState.Warmup;
        mixScrimsService.SetMatchState(MatchState.MapLoading);
        PrintMessageToAllPlayers(Core.Localizer["announcement.map.changing", map.Label]);

        var token = Core.Scheduler.DelayBySeconds(Math.Max(0, announceSeconds), () =>
        {
            // LoadMap in this same callback: the reset defers its warmup.cfg exec by a tick, which is where the level change hides the stall.
            ResetPluginState();
            LoadMap(map);
        });
        Core.Scheduler.StopOnMapChange(token);
    }

    /// <summary>
    /// Schedules a chat announcement to notify players that the specified map is loading after a 15-second delay.
    /// </summary>
    internal void ScheduleMapLoadingAnnouncement(MapDetails map)
    {
		if (cfg.DetailedLogging)
			logger.LogInformation("ScheduleMapLoadingAnnouncement: Scheduling map loading announcement in 15 seconds");

        var token = Core.Scheduler.DelayBySeconds(15, () =>
        {
            var matchState = mixScrimsService.GetCurrentMatchState();

            if (matchState == MatchState.MapLoading)
            {
                PrintMessageToAllPlayers(Core.Localizer["announcement.map.loading", map.Label]);
                LoadSelectedMap(map);
            }
        });

        Core.Scheduler.StopOnMapChange(token);
    }
    
    /// <summary>
    /// Selects a random map from the list of available maps that can be nominated for voting.
    /// </summary>
    internal MapDetails GetRandomMap()
    {
        // Reached only as the "no votes were cast" fallback, where the point is to switch away
        // from here — returning the running map would be a non-answer.
        var maps = GetMapsToVote(excludeRunningMap: true);
        if (maps.Count == 0)
        {
            maps = mapsConfig.Maps.ToList();
        }
        if (maps.Count == 0)
        {
            logger.LogError("GetRandomMap: No maps available for voting. Check configuration.");
            return new MapDetails { Name = "Mirage", Id = "de_mirage" };
        }
        var index = Random.Shared.Next(maps.Count);
        return maps[index];
    }

    /// <summary>
    /// Sets the display name for the specified team.
    /// </summary>
    internal void SetTeamName(Team team, string? name = null)
    {
        var teamName = (name is null || string.IsNullOrWhiteSpace(name)) ? null : name.Trim();

        // Update the cached override BEFORE queuing the engine command so the IMixScrims
        // snapshot getter reflects the intent immediately (the engine cvar exec is
        // NextTick, but consumers reading the snapshot might race that).
        if (team == Team.CT)
            ctTeamNameOverride = teamName;
        else if (team == Team.T)
            tTeamNameOverride = teamName;

        if (team == Team.CT)
        {
            Core.Scheduler.NextTick(() =>
            {
                if (Core.Engine is not { } engine)
                {
                    logger.LogWarning("SetTeamName: Core.Engine unavailable; skipping CT team name update.");
                    return;
                }
                if (teamName is null)
                {
                    engine.ExecuteCommand("mp_teamname_1 COUNTER-TERRORISTS");
                }
                else
                {
                    engine.ExecuteCommand($"mp_teamname_1 team_{teamName}");
                }
            });
        }
        else if (team == Team.T)
        {
            Core.Scheduler.NextTick(() =>
            {
                if (Core.Engine is not { } engine)
                {
                    logger.LogWarning("SetTeamName: Core.Engine unavailable; skipping T team name update.");
                    return;
                }
                if (teamName is null)
                {
                    engine.ExecuteCommand("mp_teamname_2 TERRORISTS");
                }
                else
                {
                    engine.ExecuteCommand($"mp_teamname_2 team_{teamName}");
                }
            });
        }
    }

    /// <summary>
    /// Assigns the Counter-Terrorist (CT) captain role to the specified player.
    /// </summary>
    internal void SetCtCaptain(IPlayer admin, string pickedPlayerName, int pickedSlot, ulong pickedSteamId)
    {
        if (admin is null)
        {
            logger.LogError("SetCtCaptain: admin is null");
            return;
        }

        // Deferred a tick like the vote and pick handlers; only PlayerID survives the hop.
        var slot = admin.PlayerID;
        Core.Scheduler.NextTick(() => SetCtCaptainOnGameThread(slot, pickedPlayerName, pickedSlot, pickedSteamId));
    }

    private void SetCtCaptainOnGameThread(int adminSlot, string pickedPlayerName, int pickedSlot, ulong pickedSteamId)
    {
        var admin = Core.PlayerManager.GetPlayer(adminSlot);
        if (admin is null || !IsPlayerValid(admin))
        {
            logger.LogWarning("SetCtCaptain: slot {Slot} left before the pick could be applied.", adminSlot);
            return;
        }

        // The page can outlive its phase, and another admin or the captain draw can fill the T slot meanwhile.
        if (!CanOpenCaptainPicker(admin))
            return;

        var player = ResolveCaptainRowTarget(pickedPlayerName, pickedSlot, pickedSteamId);

        if (player == null || !IsPlayerValid(player))
        {
            logger.LogError("SetCtCaptain: picked player is invalid");
            admin.SendChat(GetServerPrefix() + " " + Core.Localizer["error.invalid_player_picked", pickedPlayerName]);
            return;
        }

        if (IsSamePlayer(player, captainT))
        {
            logger.LogWarning("SetCtCaptain: {Player} already captains T; refusing to make them CT captain too.", SafePlayerName(player));
            PrintMessageToPlayer(admin, Core.Localizer["error.captain.already_other_side", SafePlayerName(player)]);
            return;
        }

        PrintMessageToAllPlayers(Core.Localizer["command.captain.ct", SafePlayerName(admin), SafePlayerName(player)]);
        PickCtCaptain(player);

        CloseMenuForPlayer(admin);
    }

    /// <summary>
    /// Assigns the Terrorist team captain to the specified player, as selected by an administrator.
    /// </summary>
    internal void SetTCaptain(IPlayer admin, string pickedPlayerName, int pickedSlot, ulong pickedSteamId)
    {
        if (admin is null)
        {
            logger.LogError("SetTCaptain: admin is null");
            return;
        }

        // Same deferral as SetCtCaptain above.
        var slot = admin.PlayerID;
        Core.Scheduler.NextTick(() => SetTCaptainOnGameThread(slot, pickedPlayerName, pickedSlot, pickedSteamId));
    }

    private void SetTCaptainOnGameThread(int adminSlot, string pickedPlayerName, int pickedSlot, ulong pickedSteamId)
    {
        var admin = Core.PlayerManager.GetPlayer(adminSlot);
        if (admin is null || !IsPlayerValid(admin))
        {
            logger.LogWarning("SetTCaptain: slot {Slot} left before the pick could be applied.", adminSlot);
            return;
        }

        // See SetCtCaptainOnGameThread.
        if (!CanOpenCaptainPicker(admin))
            return;

        var player = ResolveCaptainRowTarget(pickedPlayerName, pickedSlot, pickedSteamId);

        if (player == null || !IsPlayerValid(player))
        {
            logger.LogError("SetTCaptain: picked player is invalid");
            admin.SendChat(GetServerPrefix() + " " + Core.Localizer["error.invalid_player_picked", pickedPlayerName]);
            return;
        }

        if (IsSamePlayer(player, captainCt))
        {
            logger.LogWarning("SetTCaptain: {Player} already captains CT; refusing to make them T captain too.", SafePlayerName(player));
            PrintMessageToPlayer(admin, Core.Localizer["error.captain.already_other_side", SafePlayerName(player)]);
            return;
        }

        PrintMessageToAllPlayers(Core.Localizer["command.captain.t", SafePlayerName(admin), SafePlayerName(player)]);
        PickTCaptain(player);

        CloseMenuForPlayer(admin);
    }

    /// <summary>A captain row's player while its slot still reads the row's SteamID, as nothing rebuilds the page on a
    /// disconnect. Every bot reads 0, so a bot row matches by slot alone.</summary>
    private IPlayer? ResolveCaptainRowTarget(string pickedPlayerName, int pickedSlot, ulong pickedSteamId) =>
        ResolvePickTarget(pickedPlayerName, pickedSlot) is { } player && SafeSteamId(player) == pickedSteamId ? player : null;

    /// <summary>
    /// Applies a configured punishment to a player who leaves the game, if enabled.
    /// </summary>
    /// <param name="steamId">Captured by the caller while the client was live. Re-reading it here
    /// yields 0 on a leaver, which made every punishable disconnect take the bot branch below.</param>
    internal void PunishOnLeave(IPlayer? player, ulong steamId)
    {
        if (player == null)
        {
            logger.LogWarning("PunishOnLeave: player is null");
            return;
        }

        if (!cfg.PunishPlayerLeaves)
        {
            if (cfg.DetailedLogging)
                logger.LogInformation("PunishOnLeave: player leave punishment is disabled in config");
            return;
        }

        if (steamId == 0)
        {
            // A bot, or a client the engine released before anything captured its identity.
            return;
        }
        var matchState = mixScrimsService.GetCurrentMatchState();

        if (cfg.PlayerLeavePunishment.Sensitivity == 0)
        {
            if (matchState == MatchState.Match
                || matchState == MatchState.Timeout)
            {
                QueuePlayerPunishment(steamId);
            }
            else
            {
                if (cfg.DetailedLogging)
                    logger.LogInformation("PunishOnLeave: match state {MatchState} does not meet sensitivity level 0 requirements", matchState);
            }
            return;
        }

        if (cfg.PlayerLeavePunishment.Sensitivity == 1)
        {
            if (matchState == MatchState.KnifeRound
                || matchState == MatchState.PickingStartingSide
                || matchState == MatchState.Match
                || matchState == MatchState.Timeout)
            {
                QueuePlayerPunishment(steamId);
            }
            else
            {
                if (cfg.DetailedLogging)
                    logger.LogInformation("PunishOnLeave: match state {MatchState} does not meet sensitivity level 1 requirements", matchState);
            }
            return;
        }

        if (cfg.PlayerLeavePunishment.Sensitivity == 2)
        {
            if (matchState == MatchState.PickingTeam
                || matchState == MatchState.KnifeRound
                || matchState == MatchState.PickingStartingSide
                || matchState == MatchState.Match
                || matchState == MatchState.Timeout)
            {
                QueuePlayerPunishment(steamId);
            }
            else
            {
                if (cfg.DetailedLogging)
                    logger.LogInformation("PunishOnLeave: match state {MatchState} does not meet sensitivity level 2 requirements", matchState);
            }
            return;
        }
    }

    /// <summary>
    /// Queues a player for punishment based on their Steam ID, scheduling the punishment to be applied after a
    /// configured delay if the player does not rejoin.
    /// </summary>
    internal void QueuePlayerPunishment(ulong steamId)
    {
        if (playersWaitingForPunishment.Contains(steamId))
        {
            if (cfg.DetailedLogging)
                logger.LogInformation("QueuePlayerPunishment: player with SteamID {SteamId} is already queued for punishment", steamId);
            return;
        }
        playersWaitingForPunishment.Add(steamId);

        var banCommand = FormatBanCommand(steamId);
        if (string.IsNullOrWhiteSpace(banCommand))
        {
            logger.LogError("ExecutePunishmentCommand: formatted ban command is null or whitespace for SteamID {SteamId}", steamId);
            return;
        }

        var token = Core.Scheduler.DelayBySeconds(cfg.PlayerLeavePunishment.WaitBeforePunishmentSeconds, () =>
        {
            Core.Scheduler.NextTick(() =>
            { 
                _punishmentTimers.Remove(steamId);
                var players = GetPlayers();
                if (players == null)
                {
                    logger.LogWarning("PunishPlayer: players list is null, cannot verify rejoin status");
                    return;
                }

                if (players.Count == 0)
                {
                    logger.LogWarning("PunishPlayer: players list is empty, cannot verify rejoin status");
                    return;
                }

                if (players.Any(p => p.SteamID == steamId))
                {
                    if (cfg.DetailedLogging)
                        logger.LogInformation("PunishPlayer: Player {SteamId} has rejoined, skipping punishment", steamId);
                    return;
                }
                else
                {
                    if (cfg.DetailedLogging)
                        logger.LogInformation("PunishOnLeave: punishing player {SteamId} for leaving", steamId);
                    ExecutePunishmentCommand(steamId);
                }            });
        });
        _punishmentTimers[steamId] = token;
    }

    /// <summary>
    /// Executes the punishment command for the specified player, removing them from the punishment queue after
    /// execution.
    /// </summary>
    internal void ExecutePunishmentCommand(ulong steamId)
    {
        if (!playersWaitingForPunishment.Contains(steamId))
        {
            logger.LogWarning("ExecutePunishmentCommand: player with SteamID {SteamId} is no longer queued for punishment", steamId);
            return;
        }

        var banCommand = FormatBanCommand(steamId);
        if (string.IsNullOrWhiteSpace(banCommand))
        {
            logger.LogError("ExecutePunishmentCommand: formatted ban command is null or whitespace for SteamID {SteamId}", steamId);
            return;
        }
        Core.Scheduler.NextTick(() =>
        {
            if (Core.Engine is { } engine)
                engine.ExecuteCommand(banCommand);
            else
                logger.LogWarning("ExecutePunishmentCommand: Core.Engine unavailable; skipping ban command for {SteamId}.", steamId);
        });
        playersWaitingForPunishment.Remove(steamId);
        _punishmentTimers.Remove(steamId);
    }

    internal void KickPlayer(ulong steamId, string? reason)
    {
        var player = GetPlayerBySteamId(steamId);
        if (player == null)
        {
            logger.LogError("KickPlayer: player with SteamID {SteamId} not found", steamId);
            return;
        }

        if (string.IsNullOrEmpty(reason))
        {
            reason = Core.Localizer["info.kick_reason.generic"];
        }

        // KickAsync is thread-safe; Kick() is not safe outside the main game thread
        _ = player.KickAsync(reason, ENetworkDisconnectionReason.NETWORK_DISCONNECT_DISCONNECT_BY_SERVER);
    }

    /// <summary>
    /// Checks whether the active player count has dropped below the configured threshold during a match,
    /// and starts or cancels the auto-reset grace period timer accordingly.
    /// </summary>
    internal void CheckAutoResetOnLeave()
    {
        if (!cfg.AutoResetOnLeave.Enabled)
            return;

        var matchState = mixScrimsService.GetCurrentMatchState();
        if (matchState == MatchState.Warmup || matchState == MatchState.MapLoading || matchState == MatchState.MapChosen)
            return;

        var currentPlayerCount = GetPlayingPlayers().Count(p => !IsBot(p));
        var requiredPlayers = cfg.AutoResetOnLeave.MinimumPlayersRequired;

        if (currentPlayerCount < requiredPlayers)
        {
            // If no human players remain, defer reset to when the next player joins.
            // The server hibernates with 0 players so timers won't fire.
            if (currentPlayerCount == 0)
            {
                if (cfg.DetailedLogging)
                    logger.LogInformation("CheckAutoResetOnLeave: No human players remaining, deferring reset to next player join.");
                autoResetOnLeaveTimer?.Cancel();
                autoResetOnLeaveTimer = null;
                resetMixOnFirstJoin = true;
                return;
            }

            if (autoResetOnLeaveTimer != null)
            {
                if (cfg.DetailedLogging)
                    logger.LogInformation("CheckAutoResetOnLeave: Timer already running, player count {Current}/{Required}", currentPlayerCount, requiredPlayers);
                return;
            }

            if (cfg.DetailedLogging)
                logger.LogInformation("CheckAutoResetOnLeave: Player count {Current} below threshold {Required}, starting grace period of {Seconds}s", currentPlayerCount, requiredPlayers, cfg.AutoResetOnLeave.GracePeriodSeconds);

            PrintMessageToAllPlayers(Core.Localizer["announcement.auto_reset.warning", currentPlayerCount, requiredPlayers, cfg.AutoResetOnLeave.GracePeriodSeconds]);

            autoResetOnLeaveTimer = Core.Scheduler.DelayBySeconds(cfg.AutoResetOnLeave.GracePeriodSeconds, () =>
            {
                var currentState = mixScrimsService.GetCurrentMatchState();
                if (currentState == MatchState.Warmup || currentState == MatchState.MapLoading)
                {
                    autoResetOnLeaveTimer = null;
                    return;
                }

                var playersNow = GetPlayingPlayers().Count(p => !IsBot(p));
                if (playersNow < requiredPlayers)
                {
                    if (cfg.DetailedLogging)
                        logger.LogInformation("CheckAutoResetOnLeave: Grace period expired, player count {Current} still below {Required}. Resetting match.", playersNow, requiredPlayers);
                    PrintMessageToAllPlayers(Core.Localizer["announcement.auto_reset.triggered"]);
                    autoResetOnLeaveTimer = null;
                    ResetPluginState();
                }
                else
                {
                    if (cfg.DetailedLogging)
                        logger.LogInformation("CheckAutoResetOnLeave: Grace period expired but player count {Current} is now sufficient.", playersNow);
                    autoResetOnLeaveTimer = null;
                }
            });
            Core.Scheduler.StopOnMapChange(autoResetOnLeaveTimer);
        }
        else
        {
            CancelAutoResetOnLeaveTimer();
        }
    }

    /// <summary>
    /// Cancels the auto-reset grace period timer if it is currently running, and notifies players.
    /// </summary>
    internal void CancelAutoResetOnLeaveTimer(bool announce = true)
    {
        if (autoResetOnLeaveTimer != null)
        {
            if (cfg.DetailedLogging)
                logger.LogInformation("CancelAutoResetOnLeaveTimer: Cancelling auto-reset timer, player count restored.");
            autoResetOnLeaveTimer.Cancel();
            autoResetOnLeaveTimer = null;

            if (announce)
                PrintMessageToAllPlayers(Core.Localizer["announcement.auto_reset.cancelled"]);
        }
    }

    /// <summary>
    /// Stops all active announcement timers, preventing further scheduled announcements from occurring.
    /// </summary>
    internal void StopAllAnnouncmentTimers()
    {
        commandRemindersTimer?.Cancel();
        playerStatusTimer?.Cancel();
        playerStatusTimerCenterHtml?.Cancel();
        readyScoreboardTimer?.Cancel();
        captainsAnnouncementsTimer?.Cancel();
    }

    /// <summary>
    /// Stops and cancels all timers related to pre-match announcements.
    /// </summary>
    internal void StopPreMatchAnnouncementTimers()
    {
        playerStatusTimer?.Cancel();
        playerStatusTimerCenterHtml?.Cancel();
        captainsAnnouncementsTimer?.Cancel();
        // readyScoreboardTimer deliberately left running: MapChosen, which this leads to, still
        // accepts !ready.
    }
}
