using Microsoft.Extensions.Logging;
using MixScrims.Contract;
using SwiftlyS2.Shared.GameEventDefinitions;
using SwiftlyS2.Shared.GameEvents;
using SwiftlyS2.Shared.Menu;
using SwiftlyS2.Shared.Menu.Components;
using SwiftlyS2.Shared.Misc;
using SwiftlyS2.Shared.Natives;
using SwiftlyS2.Shared.Players;
using System.Numerics;

namespace MixScrims;

public partial class MixScrims
{
    internal List<IPlayer> pickedCtPlayers = [];
    internal List<IPlayer> pickedTPlayers = [];
    internal IPlayer? captainCt { get; set; }
    internal IPlayer? captainT { get; set; }
    // SteamID captured by AssignCaptain, the sole writer of the two fields above: IPlayer.SteamID
    // is a live slot read that returns 0 once the client is released.
    internal ulong captainCtSteamId;
    internal ulong captainTSteamId;
    // Snapshot fields for IMixScrims consumers (v2.0.0+). Reset in StartTeamPickingPhase
    // and cleared when the phase ends or the plugin resets.
    internal Team? activePickingTeam = null;
    internal int currentPickIndex = 0;

    // One-shot: a second pass finds the picked lists cleared and would overwrite the sealed
    // rosters with live team membership.
    internal bool teamPickingFinalized = false;

    internal const int NoPickingTeamOverride = -1;

    // int, not Team?: a consumer sets this from a worker thread, and an int cannot tear.
    internal int nextPickingTeamOverride = NoPickingTeamOverride;

    // Slots the currently-open pick menu offers. A disconnect only has to rebuild the menu
    // when it removes one of these; see HandlePlayerDisconnectTeamPickMenu.
    internal readonly HashSet<int> openPickMenuPoolSlots = [];

    // First picker, parked between the toss and the round the phase's own restart produces.
    internal Team? pendingFirstPickTeam = null;

    // A captain disconnecting re-enters the phase; the backstop must not fire into its successor.
    internal int pickPhaseEpoch = 0;

    // Set between a captain leaving under ResetOnCaptainLeave and the deferred reset landing.
    internal bool pickPhaseResetPending = false;

    // Turn-scoped twin of pickPhaseEpoch for the per-pick timeout. Separate because the phase
    // epoch cannot tell turn N from turn N+1, and the first-prompt backstop relies on it not.
    internal int pickTurnEpoch = 0;
    internal CancellationTokenSource? pickTimeoutTimer;
    internal CancellationTokenSource? pickTimeoutWarningTimer;
    internal DateTime? pickTimeoutDeadline;

    // Team of each non-captain pick, kept exactly as long as the picked rosters it describes.
    internal readonly List<Team> pickOrderMade = [];

    // Set from a pick landing until the next turn opens: PlayerPickedForTeam is raised while the picker is still active.
    internal bool pickTurnPassPending = false;

    // Seconds of warning before the auto-pick; the default 90s timeout therefore warns at 60s.
    private const int PickTimeoutWarningLeadSeconds = 30;

    // Lets the rest of the disconnect cleanup finish and the engine release the client before
    // warmup.cfg execs - a cfg exec inside the teardown window is the mp_restartgame SEGV shape.
    private const float CaptainLeaveResetDelaySeconds = 1.5f;
    // Covers a restart that dispatched but produced no round_start; 2s scheduling + 1s
    // TerminateRound delay puts the real one at ~3s.
    private const float FirstPickPromptBackstopSeconds = 6f;

    /// <summary>
    /// Initiates the team-picking phase of the match, assigning captains to teams and prompting the first captain to
    /// pick a player.
    /// </summary>
    internal void StartTeamPickingPhase()
    {
        teamPickingFinalized = false;
        // A stuck latch would stop this phase prompting at all.
        pickPhaseResetPending = false;

        StopPreMatchAnnouncementTimers();

        RemoveReadyClanTagsFromAllPlayers();

        // Clear captains whose IPlayer reference is now disposed (e.g. set before the
        // map change and the player has reconnected as a new IPlayer instance).
        EnsureCaptainsAlive();

        if (!cfg.DisableCaptains)
        {
            if (cfg.DetailedLogging)
                logger.LogInformation("StartTeamPickingPhase: Current captains - CT: {CT}, T: {T}",
                    IsPlayerConnected(captainCt) ? SafePlayerName(captainCt) : "null",
                    IsPlayerConnected(captainT) ? SafePlayerName(captainT) : "null");

            PickCaptains();

            if (captainCt == null || captainT == null)
            {
                logger.LogError("StartTeamPickingPhase: One or both captains are null.");
                // Validity-gated: the disconnect path reaches this with the leaver still in the
                // field, where a raw .Name throws and aborts the re-entry.
                logger.LogError("captainCt: {Name}", IsPlayerConnected(captainCt) ? SafePlayerName(captainCt) : "null");
                logger.LogError("captainT: {Name}", IsPlayerConnected(captainT) ? SafePlayerName(captainT) : "null");
                logger.LogError("StartTeamPickingPhase: Valid players in the server: {Count}", GetPlayers().Count);
                logger.LogError("StartTeamPickingPhase: Aborting team picking phase.");
                PrintMessageToAllPlayers(Core.Localizer["error.captain.selection_failed"]);
                ResetPluginState();
                return;
            }

            if (cfg.DetailedLogging)
            {
                // Cache captain SteamIDs once and use SafeSteamId on roster entries; picked lists
                // can hold disposed IPlayer refs and a raw .SteamID read on those throws.
                var captainCtIdLog = SafeSteamId(captainCt);
                var captainTIdLog = SafeSteamId(captainT);
                logger.LogInformation("StartTeamPickingPhase: Before validation - pickedCt: {CtCount}, pickedT: {TCount}", pickedCtPlayers.Count, pickedTPlayers.Count);
                logger.LogInformation("StartTeamPickingPhase: CT captain in picked list: {InList}", captainCtIdLog != 0 && pickedCtPlayers.Any(p => SafeSteamId(p) == captainCtIdLog));
                logger.LogInformation("StartTeamPickingPhase: T captain in picked list: {InList}", captainTIdLog != 0 && pickedTPlayers.Any(p => SafeSteamId(p) == captainTIdLog));
            }

            // Ensure captains are in picked lists (handles captains set during Warmup state)
            if (captainCt != null && IsPlayerValid(captainCt))
            {
                var captainCtId = captainCt.SteamID;
                if (!pickedCtPlayers.Any(p => SafeSteamId(p) == captainCtId))
                {
                    if (cfg.DetailedLogging)
                        logger.LogInformation("StartTeamPickingPhase: Adding CT Captain {PlayerName} to pickedCtPlayers.", captainCt.Name);
                    pickedCtPlayers.Add(captainCt);
                }
            }

            if (captainT != null && IsPlayerValid(captainT))
            {
                var captainTId = captainT.SteamID;
                if (!pickedTPlayers.Any(p => SafeSteamId(p) == captainTId))
                {
                    if (cfg.DetailedLogging)
                        logger.LogInformation("StartTeamPickingPhase: Adding T Captain {PlayerName} to pickedTPlayers.", captainT.Name);
                    pickedTPlayers.Add(captainT);
                }
            }

            if (cfg.DetailedLogging)
            {
                logger.LogInformation("StartTeamPickingPhase: After validation - pickedCt: {CtCount}, pickedT: {TCount}", pickedCtPlayers.Count, pickedTPlayers.Count);
            }
        }

        if (cfg.SkipTeamPicking)
        {
            if (cfg.DetailedLogging)
                logger.LogInformation("StartTeamPickingPhase: Team picking is disabled in configuration.");
            SkipTeamPickingPhase();
            return;
        }

        if (cfg.DisableCaptains)
        {
            if (cfg.DetailedLogging)
                logger.LogInformation("StartTeamPickingPhase: Captains is disabled in configuration, auto-assigning teams based on current positions.");
            SkipTeamPickingPhase();
            return;
        }

        mixScrimsService.SetMatchState(MatchState.PickingTeam);        

        PauseMatch();
        if (Core.Engine is { } pickEngine)
            pickEngine.ExecuteCommand("exec mixscrims/teampick.cfg");
        else
            logger.LogWarning("StartTeamPickingPhase: Core.Engine unavailable; skipping teampick.cfg.");

        MovePlayersToDesignatedTeamsPrePick();

        // Primed before the restart below so CCSGameRules::Think never observes a stale
        // limit while the players just moved onto their picked sides are reconciled.
        // Symmetric to StartMatch / StartKnifeRound.
        RelaxEngineTeamLimits("StartTeamPickingPhase");

        // teampick.cfg must not issue mp_restartgame - the plugin owns this round transition.
        // The unpause has to land first because TerminateRound is a no-op while WarmupPeriod is
        // set and the cfg's own mp_warmup_end needs a beat to settle;
        // HandleRoundPrestartPreKnifeRound re-applies the pause on the round that lands. Both
        // callbacks bail if the phase already ended - bot captains auto-pick, so the whole ladder
        // can complete within a tick.
        var pickUnpauseToken = Core.Scheduler.DelayBySeconds(1.5f, () =>
        {
            if (mixScrimsService.GetCurrentMatchState() != MatchState.PickingTeam)
                return;
            UnpauseMatch();
        });
        Core.Scheduler.StopOnMapChange(pickUnpauseToken);

        var pickRestartToken = Core.Scheduler.DelayBySeconds(2f, () =>
        {
            if (mixScrimsService.GetCurrentMatchState() != MatchState.PickingTeam)
            {
                logger.LogWarning("StartTeamPickingPhase: state changed before TerminateRound (now {State}); skipping manual restart.", mixScrimsService.GetCurrentMatchState());
                return;
            }
            if (!RestartRoundManually("StartTeamPickingPhase", RoundEndReason.GameCommencing, 1.0f))
            {
                logger.LogWarning("StartTeamPickingPhase: restart did not dispatch; re-pausing so the pick phase stays frozen.");
                PauseMatch();
                // No restart means no round_start, so nothing else will ever open the menu.
                OpenFirstPickPrompt("restart-failed");
            }
        });
        Core.Scheduler.StopOnMapChange(pickRestartToken);

        // Connection, not IsPlayerValid: that demands a pawn, which a captain drawn right after
        // a map change does not have yet - and the name would blank out to the engine default.
        SetTeamName(Team.CT, IsPlayerConnected(captainCt) ? SafePlayerName(captainCt) : null);
        SetTeamName(Team.T, IsPlayerConnected(captainT) ? SafePlayerName(captainT) : null);

        // Reset per-phase snapshot fields. currentPickIndex counts captains' implicit
        // self-picks as 1 and 2 — increment now. Raised for bot captains too so the
        // pick-index sequence a consumer observes has no gaps.
        currentPickIndex = 0;
        if (captainCt != null && IsPlayerValid(captainCt))
        {
            currentPickIndex++;
            mixScrimsService.RaisePlayerPickedForTeam(Team.CT, SafeSteamId(captainCt), currentPickIndex);
        }
        if (captainT != null && IsPlayerValid(captainT))
        {
            currentPickIndex++;
            mixScrimsService.RaisePlayerPickedForTeam(Team.T, SafeSteamId(captainT), currentPickIndex);
        }

        // Consumed here, not at phase entry: every abort above returns before a toss happens.
        var pickFirst = ConsumeNextPickingTeamOverride()
            ?? (Random.Shared.Next(2, 4) == 3 ? Team.CT : Team.T);
        activePickingTeam = pickFirst;
        pickTurnPassPending = false;
        mixScrimsService.RaiseTeamPickingStarted(pickFirst);

        // The menu waits for the restart above to land, so captains pick over a round that has
        // already reset and respawned them. activePickingTeam and the event stay here, leaving a
        // consumer's view of the phase unchanged.
        pendingFirstPickTeam = pickFirst;
        var thisPhase = ++pickPhaseEpoch;
        var pickPromptBackstopToken = Core.Scheduler.DelayBySeconds(FirstPickPromptBackstopSeconds, () =>
        {
            if (pickPhaseEpoch != thisPhase) return;
            OpenFirstPickPrompt("backstop");
        });
        Core.Scheduler.StopOnMapChange(pickPromptBackstopToken);
    }

    /// <summary>Opens the first captain's pick menu, latched so its three callers cannot double it.</summary>
    private void OpenFirstPickPrompt(string callSite)
    {
        if (pendingFirstPickTeam is not { } team) return;
        if (mixScrimsService.GetCurrentMatchState() != MatchState.PickingTeam)
        {
            pendingFirstPickTeam = null;
            return;
        }

        pendingFirstPickTeam = null;

        if (cfg.DetailedLogging)
            logger.LogInformation("OpenFirstPickPrompt[{Site}]: prompting the {Team} captain.", callSite, team);

        PromptCaptainToPickPlayer(team == Team.CT ? captainCt : captainT, team);
    }

    /// <summary>
    /// The round the pick phase's own restart produced: players have respawned, so this is where
    /// the first pick menu opens.
    /// </summary>
    [GameEventHandler(HookMode.Post)]
    public HookResult HandleRoundStartPickingTeam(EventRoundStart @event)
    {
        OpenFirstPickPrompt("round_start");
        return HookResult.Continue;
    }

    /// <summary>
    /// Queues the <c>ResetOnCaptainLeave</c> reset. Deferred, never inline: this runs inside
    /// player_disconnect, and ResetPluginState ends in StartWarmup -> warmup.cfg, which is the
    /// exec-during-client-teardown shape that SEGVs the host. The delay also lets the remaining
    /// cleanup steps run against the pre-reset rosters.
    /// </summary>
    internal void ScheduleCaptainLeaveReset(string captainName)
    {
        if (pickPhaseResetPending) return;
        pickPhaseResetPending = true;

        CancelPickTurnTimers();
        PrintMessageToAllPlayers(Core.Localizer["announcement.team_picking.captain_left_reset", captainName]);
        logger.LogWarning("ScheduleCaptainLeaveReset: {Captain} left during team picking; resetting the mix.", captainName);

        var thisPhase = pickPhaseEpoch;
        var resetToken = Core.Scheduler.DelayBySeconds(CaptainLeaveResetDelaySeconds, () =>
        {
            // ResetVariables bumps the epoch, so anything that already reset us lands here as a mismatch.
            if (pickPhaseEpoch != thisPhase || !pickPhaseResetPending) return;

            // Cleared on every remaining path: a latch left set blocks the next phase from prompting.
            pickPhaseResetPending = false;
            if (mixScrimsService.GetCurrentMatchState() != MatchState.PickingTeam) return;
            ResetPluginState();
        });
        Core.Scheduler.StopOnMapChange(resetToken);
    }

    /// <summary>Drops the pick-timeout timers so a superseded turn cannot auto-pick.</summary>
    internal void CancelPickTurnTimers()
    {
        pickTimeoutWarningTimer?.Cancel();
        pickTimeoutWarningTimer = null;
        pickTimeoutTimer?.Cancel();
        pickTimeoutTimer = null;
        pickTimeoutDeadline = null;
    }

    /// <summary>
    /// Arms the backstop that picks for a captain who never clicks: an AFK captain strands the
    /// ladder exactly as a disconnected one does, and only the first prompt had a backstop.
    /// </summary>
    private void ArmPickTimeout(Team team, int turn)
    {
        var timeout = cfg.PickTimeoutSeconds;
        if (timeout <= 0) return;

        if (timeout > PickTimeoutWarningLeadSeconds)
        {
            pickTimeoutWarningTimer = Core.Scheduler.DelayBySeconds(timeout - PickTimeoutWarningLeadSeconds, () =>
            {
                if (pickTurnEpoch != turn || activePickingTeam != team) return;
                if (mixScrimsService.GetCurrentMatchState() != MatchState.PickingTeam) return;

                var captain = team == Team.CT ? captainCt : captainT;
                if (!IsPlayerValid(captain)) return;
                PrintMessageToPlayer(captain, Core.Localizer["announcement.team_picking.pick_timeout_warning", PickTimeoutWarningLeadSeconds]);
            });
            Core.Scheduler.StopOnMapChange(pickTimeoutWarningTimer);
        }

        pickTimeoutTimer = Core.Scheduler.DelayBySeconds(timeout, () => AutoPickForCaptain(team, turn));
        Core.Scheduler.StopOnMapChange(pickTimeoutTimer);
        pickTimeoutDeadline = DateTime.UtcNow.AddSeconds(timeout);
    }

    /// <summary>
    /// Picks at random on a silent captain's behalf, through the entry point their own click uses
    /// so a consumer cannot tell the two apart.
    /// </summary>
    private void AutoPickForCaptain(Team team, int turn)
    {
        if (pickTurnEpoch != turn || activePickingTeam != team) return;
        if (mixScrimsService.GetCurrentMatchState() != MatchState.PickingTeam) return;
        if (pickPhaseResetPending) return;

        var captain = team == Team.CT ? captainCt : captainT;
        if (captain == null || !IsPlayerValid(captain))
        {
            // The disconnect path owns replacing or resetting.
            logger.LogWarning("AutoPickForCaptain: the {Team} captain is gone; skipping the auto-pick.", team);
            return;
        }

        var pool = BuildPickPool(captain, -1);
        if (pool.Count == 0)
        {
            activePickingTeam = null;
            Core.Scheduler.NextTick(() => CompleteTeamPicking());
            return;
        }

        var choice = pool[Random.Shared.Next(pool.Count)];
        var captainName = SafePlayerName(captain);
        var choiceName = IsPlayerValid(choice) ? SafePlayerName(choice) : string.Empty;
        var choiceSlot = SafePlayerId(choice);

        logger.LogWarning("AutoPickForCaptain: {Captain} did not pick within {Seconds}s; auto-picking {Player} for {Team}.",
            captainName, cfg.PickTimeoutSeconds, choiceName, team);

        CloseMenuForPlayer(captain);
        PrintMessageToAllPlayers(Core.Localizer["announcement.team_picking.pick_timeout", captainName]);

        if (team == Team.CT)
            AssignPickedPlayerToTeamCt(captain, choiceName, choiceSlot);
        else
            AssignPickedPlayerToTeamT(captain, choiceName, choiceSlot);
    }

    private Team? ConsumeNextPickingTeamOverride()
    {
        var raw = Interlocked.Exchange(ref nextPickingTeamOverride, NoPickingTeamOverride);
        if (raw == NoPickingTeamOverride)
            return null;

        var team = (Team)raw;
        if (cfg.DetailedLogging)
            logger.LogInformation("StartTeamPickingPhase: {Team} picks first, set through SetNextPickingTeam.", team);
        return team;
    }

    /// <summary>
    /// Skips the team picking phase and automatically assigns players to teams based on their current state and
    /// configuration settings.
    /// </summary>
    internal void SkipTeamPickingPhase()
    {
        mixScrimsService.SetMatchState(MatchState.PickingTeam);

        if (Core.Engine is { } skipPickEngine)
            skipPickEngine.ExecuteCommand("exec mixscrims/teampick.cfg");
        else
            logger.LogWarning("SkipTeamPickingPhase: Core.Engine unavailable; skipping teampick.cfg.");
        PauseMatch();

        var players = GetPlayingPlayers();

        if (!cfg.DisableCaptains)
        {
            if (captainCt != null && captainCt.IsValid)
            {
                // Cache captain SteamID once and use SafeSteamId on roster entries to keep the
                // RemoveAll safe against disposed IPlayer refs surfaced by GetPlayingPlayers.
                var captainCtId = captainCt.SteamID;
                players.RemoveAll(p => SafeSteamId(p) == captainCtId);
                playingCtPlayers.Add(captainCt);
            }

            if (captainT != null && captainT.IsValid)
            {
                var captainTId = captainT.SteamID;
                players.RemoveAll(p => SafeSteamId(p) == captainTId);
                playingTPlayers.Add(captainT);
            }
        }

        foreach (var player in players)
        {
            if (player != null
                && player.IsValid
                && player.PlayerPawn != null)
            {
                // Cache the live loop-var SteamID once; playingCt/TPlayers may hold disposed
                // refs so predicate reads use SafeSteamId.
                var playerId = player.SteamID;
                if ((Team)player.PlayerPawn.TeamNum == Team.T && !playingTPlayers.Any(p => SafeSteamId(p) == playerId))
                {
                    if (cfg.MoveOverflowPlayersToSpec)
                    {
                        if (playingTPlayers.Count >= cfg.MinimumReadyPlayers / 2)
                        {
                            if (cfg.DetailedLogging)
                                logger.LogInformation("SkipTeamPickingPhase: Disregarding overflow T player {PlayerName}", player.Name);
                            continue;
                        }
                    }

                    if (cfg.DetailedLogging)
                        logger.LogInformation("SkipTeamPickingPhase: Adding {PlayerName} to T picked players", player.Name);
                    playingTPlayers.Add(player);
                }

                if ((Team)player.PlayerPawn.TeamNum == Team.CT && !playingCtPlayers.Any(p => SafeSteamId(p) == playerId))
                {
                    if (cfg.MoveOverflowPlayersToSpec)
                    {
                        if (playingCtPlayers.Count >= cfg.MinimumReadyPlayers / 2)
                        {
                            if (cfg.DetailedLogging)
                                logger.LogInformation("SkipTeamPickingPhase: Disregarding overflow CT player {PlayerName}", player.Name);
                            continue;
                        }
                    }

                    if (cfg.DetailedLogging)
                        logger.LogInformation("SkipTeamPickingPhase: Adding {PlayerName} to CT picked players", player.Name);
                    playingCtPlayers.Add(player);
                }
            }
        }

        MovePlayersToDesignatedTeamsPreMatch();
        if (!cfg.DisableCaptains && captainCt != null && captainT != null)
        {
            SetTeamName(Team.CT, captainCt.Name);
            SetTeamName(Team.T, captainT.Name);
        }
        CompleteTeamPicking();
    }

    /// <summary>
    /// Promotes the picked rosters to the playing ones, guarantees both captains and tears down
    /// the pick phase's presentation.
    /// </summary>
    internal void FinalizeTeamPicking()
    {
        if (teamPickingFinalized)
        {
            if (cfg.DetailedLogging)
                logger.LogInformation("FinalizeTeamPicking: rosters already sealed for this match; ignoring duplicate.");
            return;
        }
        teamPickingFinalized = true;

        activePickingTeam = null;
        CancelPickTurnTimers();
        pickOrderMade.Clear();

        EnsureCaptainsAlive();

        if (pickedCtPlayers.Count == 0)
        {
            logger.LogWarning("FinalizeTeamPicking: No players picked for CT team. Setting current CT players as playingCtPlayers");
            var currentCtPlayers = GetPlayersInTeam(Team.CT);
            playingCtPlayers = currentCtPlayers.ToList();
        }
        else
        {
            playingCtPlayers = pickedCtPlayers.ToList();
            pickedCtPlayers.Clear();
        }

        if (pickedTPlayers.Count == 0)
        {
            logger.LogWarning("FinalizeTeamPicking: No players picked for T team. Setting current T players as playingTPlayers");
            var currentTPlayers = GetPlayersInTeam(Team.T);
            playingTPlayers = currentTPlayers.ToList();
        }
        else
        {
            playingTPlayers = pickedTPlayers.ToList();
            pickedTPlayers.Clear();
        }

        if (captainCt != null && IsPlayerValid(captainCt))
        {
            var captainCtId = captainCt.SteamID;
            if (!playingCtPlayers.Any(p => SafeSteamId(p) == captainCtId))
            {
                if (cfg.DetailedLogging)
                    logger.LogInformation("FinalizeTeamPicking: Adding manually-set CT Captain {PlayerName} to playingCtPlayers.", captainCt.Name);
                playingCtPlayers.Add(captainCt);
            }
        }

        if (captainT != null && IsPlayerValid(captainT))
        {
            var captainTId = captainT.SteamID;
            if (!playingTPlayers.Any(p => SafeSteamId(p) == captainTId))
            {
                if (cfg.DetailedLogging)
                    logger.LogInformation("FinalizeTeamPicking: Adding manually-set T Captain {PlayerName} to playingTPlayers.", captainT.Name);
                playingTPlayers.Add(captainT);
            }
        }

        if (captainCt == null && playingCtPlayers.Count > 0)
        {
            AssignCaptain(Team.CT, playingCtPlayers[0]);
            if (cfg.DetailedLogging)
                logger.LogInformation("FinalizeTeamPicking: CT Captain not set, assigning {PlayerName} as CT Captain.", captainCt!.Name);
        }

        if (captainT == null && playingTPlayers.Count > 0)
        {
            AssignCaptain(Team.T, playingTPlayers[0]);
            if (cfg.DetailedLogging)
                logger.LogInformation("FinalizeTeamPicking: T Captain not set, assigning {PlayerName} as T Captain.", captainT!.Name);
        }

        readyPlayers.Clear();

        StopPreMatchAnnouncementTimers();

        if (cfg.ShowReadyStatusInScoreboard)
            RemoveReadyClanTagsFromAllPlayers();

        if (captainCt != null && IsPlayerValid(captainCt))
        {
            var ctSession = Core.Menu.GetSession(captainCt);
            if (ctSession != null)
            {
                ctSession.Close();
                if (cfg.DetailedLogging)
                    logger.LogInformation("FinalizeTeamPicking: Closed open menu for CT captain {PlayerName}", captainCt.Name);
            }
        }

        if (captainT != null && IsPlayerValid(captainT))
        {
            var tSession = Core.Menu.GetSession(captainT);
            if (tSession != null)
            {
                tSession.Close();
                if (cfg.DetailedLogging)
                    logger.LogInformation("FinalizeTeamPicking: Closed open menu for T captain {PlayerName}", captainT.Name);
            }
        }
    }

    /// <summary>The knife-round decision <see cref="CompleteTeamPicking"/> takes, which <c>IMixScrims.GetKnifeRoundEnabled</c> reports.</summary>
    internal bool KnifeRoundEnabled =>
        !(cfg.SkipKnifeRoundWhenPickingAndCaptainsDisabled && cfg.DisableCaptains && cfg.SkipTeamPicking);

    /// <summary>
    /// The single exit from a completed pick ladder, and the one place deciding whether a knife
    /// round runs.
    /// </summary>
    internal void CompleteTeamPicking()
    {
        if (phaseProgressionHeld)
        {
            // Sealed even when held: StartMatch kicks everyone outside the playing rosters.
            FinalizeTeamPicking();
            if (cfg.DetailedLogging)
                logger.LogInformation("CompleteTeamPicking: phase progression is held; rosters sealed, next phase left to the consumer.");
            return;
        }

        // Skipping the knife round also drops the captainless whole-team side vote that follows it.
        if (!KnifeRoundEnabled)
        {
            if (cfg.DetailedLogging)
                logger.LogInformation("CompleteTeamPicking: knife round skipped by config; starting the match on the sides team picking assigned.");
            StartMatchWithoutKnifeRound();
            return;
        }

        StartKnifeRound();
    }

    /// <summary>
    /// Seals the rosters and goes straight to the match, skipping the knife round.
    /// </summary>
    internal void StartMatchWithoutKnifeRound()
    {
        FinalizeTeamPicking();
        // StartMatch honours KickPlayersNotInMatch on its own tail; kicking here double-fires it.
        StartMatch();
    }

    /// <summary>
    /// The players a captain may still pick. Slot-keyed, NOT SteamID-keyed: every bot reports
    /// SteamID 0, so a SteamID compare empties the pool in a TestMode lobby and skips the phase.
    /// Same filter as MixScrimsService.GetUnpickedPlayerSlots, so the built-in menu,
    /// consumer-built menus and the timeout auto-pick agree on who is pickable.
    /// </summary>
    private List<IPlayer> BuildPickPool(IPlayer? captain, int excludeSlot)
    {
        var players = GetPlayers();
        var captainSlot = SafePlayerId(captain);
        var pickedSlots = new HashSet<int>();
        foreach (var picked in pickedCtPlayers.Concat(pickedTPlayers))
        {
            var slot = SafePlayerId(picked);
            if (slot >= 0) pickedSlots.Add(slot);
        }
        players.RemoveAll(p =>
        {
            var slot = SafePlayerId(p);
            return slot < 0 || slot == captainSlot || slot == excludeSlot || pickedSlots.Contains(slot);
        });
        return players;
    }

    /// <summary>
    /// The picks made, then the rest of the ladder as it will run: strict CT/T alternation from the
    /// team picking next until <c>MinimumReadyPlayers</c> are picked or the pool runs dry.
    /// </summary>
    internal List<Team> BuildPickOrder()
    {
        if (MatchState != MatchState.PickingTeam || teamPickingFinalized) return [];

        List<Team> order = [.. pickOrderMade];
        if (activePickingTeam is not { } team) return order;
        if (pickTurnPassPending) team = team == Team.CT ? Team.T : Team.CT;

        var remaining = Math.Min(
            cfg.MinimumReadyPlayers - (pickedCtPlayers.Count + pickedTPlayers.Count),
            BuildPickPool(team == Team.CT ? captainCt : captainT, -1).Count);
        for (var i = 0; i < remaining; i++)
        {
            order.Add(team);
            team = team == Team.CT ? Team.T : Team.CT;
        }
        return order;
    }

    /// <summary>
    /// Prompts the specified team captain to select a player for their team.
    /// <paramref name="excludeSlot"/> drops one slot, for callers that run while a player is
    /// leaving and still reads as valid.
    /// </summary>
    internal void PromptCaptainToPickPlayer(IPlayer? captain, Team team, int excludeSlot = -1)
    {
        openPickMenuPoolSlots.Clear();
        CancelPickTurnTimers();
        var thisTurn = ++pickTurnEpoch;

        // Nothing drawn here survives the reset that is already queued.
        if (pickPhaseResetPending) return;

        if (captain == null || !IsPlayerValid(captain))
        {
            // The ladder hands the captain field straight back in after every pick, so a captain
            // who left between two picks arrives here. Returning would strand the phase: no menu
            // open, nothing scheduled to reopen one, and only the first prompt has a backstop.
            logger.LogWarning("PromptCaptainToPickPlayer: the {Team} captain is gone; re-picking before prompting.", team);

            // Via PickCt/TCaptain, not EnsureCaptainsAlive: the picked roster and clan tag follow.
            if (team == Team.CT) PickCtCaptain(null);
            else PickTCaptain(null);

            captain = team == Team.CT ? captainCt : captainT;

            if (captain == null || !IsPlayerValid(captain))
            {
                logger.LogError("PromptCaptainToPickPlayer: no {Team} captain could be drawn; resetting.", team);
                PrintMessageToAllPlayers(Core.Localizer["error.captain.selection_failed"]);
                ResetPluginState();
                return;
            }
        }

        // Track whose turn to pick is active so IMixScrims.GetActivePickingTeam reflects it.
        activePickingTeam = team;
        pickTurnPassPending = false;

        var players = BuildPickPool(captain, excludeSlot);

        if (players.Count == 0)
        {
            logger.LogWarning("PromptCaptainToPickPlayer: No players available to pick.");
            activePickingTeam = null;
            Core.Scheduler.NextTick(() => CompleteTeamPicking());
            return;
        }

        if (team == Team.CT)
        {
            PrintMessageToAllPlayers(Core.Localizer["announcement.team_picking.turn_to_pick.ct", captain.Name]);
        }

        if (team == Team.T)
        {
            PrintMessageToAllPlayers(Core.Localizer["announcement.team_picking.turn_to_pick.t", captain.Name]);
        }

        // Bot: auto-pick random player
        if (IsBot(captain))
        {
            var randomIndex = Random.Shared.Next(players.Count);
            var selectedPlayer = players[randomIndex];
            var selectedPlayerName = selectedPlayer.Name;
            var selectedPlayerSlot = SafePlayerId(selectedPlayer);
            if (cfg.DetailedLogging)
            {
                logger.LogInformation("PromptCaptainToPickPlayer: {Team} captain {CaptainName} is a bot; auto-picking {PlayerName}.",
                    team == Team.CT ? "CT" : "T", captain.Name, selectedPlayerName);
            }
            if (team == Team.CT)
            {
                AssignPickedPlayerToTeamCt(captain, selectedPlayerName, selectedPlayerSlot);
            }
            else
            {
                AssignPickedPlayerToTeamT(captain, selectedPlayerName, selectedPlayerSlot);
            }
            return;
        }

        // No exit. Key bindings are stored per menu id, so no closable menu may reuse this id.
        var builder = Core.Menu
            .CreateMenu("mixscrims.team-pick")
            .AddHeader(new TitleComponent(Core.Localizer["menu.team_picking", team == Team.CT ? "CT" : "T"]) { Overflow = MenuTextOverflow.None })
            .WithAction(MenuActions.Close.Name, MenuKey.None);

        foreach (var player in players)
        {
            var displayName = player.Name ?? $"#{player.PlayerID}";
            var pickedSlot = SafePlayerId(player);
            openPickMenuPoolSlots.Add(pickedSlot);
            var button = new ButtonComponent(displayName) { Tag = pickedSlot };
            if (team == Team.CT)
            {
                button.OnSelect = async ctx =>
                {
                    AssignPickedPlayerToTeamCt(captain, displayName, pickedSlot);
                };
            }
            else
            {
                button.OnSelect = async ctx =>
                {
                    AssignPickedPlayerToTeamT(captain, displayName, pickedSlot);
                };
            }
            if (cfg.DetailedLogging)
                logger.LogInformation("PromptCaptainToPickPlayer: Added option {PlayerName} for {CaptainName} ({Team})", displayName, captain.Name, team == Team.CT ? "CT" : "T");
            builder.Add(button);
        }

        var menu = TryBuildMenu(builder, "mixscrims.team-pick");
        if (IsPlayerValid(captain) && !suppressBuiltInMenus)
        {
            if (cfg.DetailedLogging)
                logger.LogInformation("PromptCaptainToPickPlayer: Displaying picking menu to {CaptainName} for team {Team}", captain.Name, team == Team.CT ? "CT" : "T");
            TryOpenMenu(menu, captain);
        }

        // Armed for a suppressed or failed menu too: a consumer's own menu can go unanswered just as this one can.
        ArmPickTimeout(team, thisTurn);
    }

    /// <summary>
    /// Assigns captains for the teams if they have not already been selected.
    /// </summary>
    internal void PickCaptains()
    {
        if (cfg.DisableCaptains)
        {
            if (cfg.DetailedLogging)
                logger.LogInformation("PickCaptains: Captains are disabled in configuration.");
            return;
        }

        if (captainCt == null)
        {
            if (cfg.DetailedLogging)
                logger.LogInformation("PickCaptains: CT captain is null, picking now.");
            PickCtCaptain(null);
        }
        if (captainT == null)
        {
            if (cfg.DetailedLogging)
                logger.LogInformation("PickCaptains: T captain is null, picking now.");
            PickTCaptain(null);
        }

    }

    /// <summary>
    /// Assigns a Counter-Terrorist team captain.
    /// </summary>
    internal void PickCtCaptain(IPlayer? player)
    {
        var matchState = mixScrimsService.GetCurrentMatchState();
        // Slot, not SteamID: bots all share SteamID 0. -1 means "no prior captain",
        // which always announces.
        var previousCtSlot = captainCt != null ? SafePlayerId(captainCt) : -1;
        if (captainCt != null)
        {
            // Cache the outgoing captain's SteamID once and use SafeSteamId on roster entries;
            // captainCt itself and the roster items can both be disposed here (stale ref from
            // before a map change / reconnect). Skip the containment check when the outgoing
            // captain has no readable SteamID - .Remove(captainCt) below still works by
            // reference identity, but the .Any check would otherwise match every disposed
            // ghost that shares SafeSteamId == 0.
            var outgoingCtId = SafeSteamId(captainCt);
            if (matchState == MatchState.PickingTeam || matchState == MatchState.MapChosen)
            {
                if (outgoingCtId != 0 && pickedCtPlayers.Any(p => SafeSteamId(p) == outgoingCtId))
                {
                    pickedCtPlayers.Remove(captainCt);
                }
            }
            if (matchState == MatchState.KnifeRound)
            {
                if (outgoingCtId != 0 && playingCtPlayers.Any(p => SafeSteamId(p) == outgoingCtId))
                {
                    playingCtPlayers.Remove(captainCt);
                }
            }
            // Outgoing captain: strip the [Captain CT] prefix so the tag doesn't linger on
            // the player being replaced (admin re-pick / volunteer swap).
            RemoveCaptainClanTagFromPlayer(captainCt);
        }

        AssignCaptain(Team.CT, player);

        if (captainCt == null || !IsPlayerValid(captainCt))
        {
            if (player == null)
            {
                if (cfg.DetailedLogging)
                    logger.LogInformation("PickCtCaptain: no captain supplied, picking at random for CT team.");
            }
            else
            {
                logger.LogError("PickCtCaptain: supplied player is invalid, picking random captain for CT team.");
            }

            AssignCaptain(Team.CT, PickRandomCaptain(Team.CT));
        }

        if (captainCt != null)
        {
            if (matchState == MatchState.PickingTeam || matchState == MatchState.MapChosen)
            {
                // Slot, not SteamID: a bot captain reads 0 and would match any other bot here. A
                // re-pick draws from this roster, and a duplicate inflates the phase's end total.
                var repickedCtSlot = SafePlayerId(captainCt);
                if (!pickedCtPlayers.Any(p => SafePlayerId(p) == repickedCtSlot))
                    pickedCtPlayers.Add(captainCt);
            }
            if (matchState == MatchState.KnifeRound)
            {
                // Slot, not SteamID: a bot captain reads 0 and would match any other bot already here.
                var newCtSlot = SafePlayerId(captainCt);
                if (!playingCtPlayers.Any(p => SafePlayerId(p) == newCtSlot))
                    playingCtPlayers.Add(captainCt);
            }

            SetCaptainClanTag(captainCt, Team.CT);

            if (cfg.DetailedLogging)
                logger.LogInformation("PickCtCaptain: picked {PlayerName}", captainCt.Name);
            // Idempotent re-pick (repeated confirm click, EnsureCaptainsAlive re-run):
            // the roster churn above is harmless but the announcement would be a duplicate.
            if (SafePlayerId(captainCt) != previousCtSlot)
                PrintMessageToAllPlayers(Core.Localizer["announcement.team_picking.picked.captain.ct", captainCt.Name]);
        }
        else
        {
            logger.LogError("PickCtCaptain: Failed to pick a CT captain.");
        }
    }

    /// <summary>
    /// Assigns a Counter-Terrorist team captain.
    /// </summary>
    internal void PickTCaptain(IPlayer? player)
    {
        var matchState = mixScrimsService.GetCurrentMatchState();
        // Slot, not SteamID: bots all share SteamID 0. -1 means "no prior captain",
        // which always announces.
        var previousTSlot = captainT != null ? SafePlayerId(captainT) : -1;
        if (captainT != null)
        {
            // Cache outgoing captain's SteamID once and use SafeSteamId on roster entries; same
            // disposed-ref safety as PickCtCaptain. Skip the containment check when the outgoing
            // captain has no readable SteamID so the .Any doesn't falsely match disposed ghosts.
            var outgoingTId = SafeSteamId(captainT);
            if (matchState == MatchState.PickingTeam || matchState == MatchState.MapChosen)
            {
                if (outgoingTId != 0 && pickedTPlayers.Any(p => SafeSteamId(p) == outgoingTId))
                {
                    pickedTPlayers.Remove(captainT);
                }
            }
            if (matchState == MatchState.KnifeRound)
            {
                if (outgoingTId != 0 && playingTPlayers.Any(p => SafeSteamId(p) == outgoingTId))
                {
                    playingTPlayers.Remove(captainT);
                }
            }
            // Outgoing captain: strip the [Captain T] prefix so the tag doesn't linger on
            // the player being replaced (admin re-pick / volunteer swap).
            RemoveCaptainClanTagFromPlayer(captainT);
        }

        AssignCaptain(Team.T, player);

        if (captainT == null || !IsPlayerValid(captainT))
        {
            if (player == null)
            {
                if (cfg.DetailedLogging)
                    logger.LogInformation("PickTCaptain: no captain supplied, picking at random for T team.");
            }
            else
            {
                logger.LogError("PickTCaptain: supplied player is invalid, picking random captain for T team.");
            }

            AssignCaptain(Team.T, PickRandomCaptain(Team.T));
        }

        if (captainT != null)
        {
            if (matchState == MatchState.PickingTeam || matchState == MatchState.MapChosen)
            {
                // See the CT twin above.
                var repickedTSlot = SafePlayerId(captainT);
                if (!pickedTPlayers.Any(p => SafePlayerId(p) == repickedTSlot))
                    pickedTPlayers.Add(captainT);
            }
            if (matchState == MatchState.KnifeRound)
            {
                // Slot, not SteamID: a bot captain reads 0 and would match any other bot already here.
                var newTSlot = SafePlayerId(captainT);
                if (!playingTPlayers.Any(p => SafePlayerId(p) == newTSlot))
                    playingTPlayers.Add(captainT);
            }

            SetCaptainClanTag(captainT, Team.T);

            if (cfg.DetailedLogging)
                logger.LogInformation("PickTCaptain: picked {PlayerName}", captainT.Name);
            // Idempotent re-pick (repeated confirm click, EnsureCaptainsAlive re-run):
            // the roster churn above is harmless but the announcement would be a duplicate.
            if (SafePlayerId(captainT) != previousTSlot)
                PrintMessageToAllPlayers(Core.Localizer["announcement.team_picking.picked.captain.t", captainT.Name]);
        }
        else
        {
            logger.LogError("PickTCaptain: Failed to pick a T captain.");
        }

    }

    /// <summary>
    /// Selects a random player to serve as a captain from the list of currently playing players.
    /// </summary>
    internal IPlayer? PickRandomCaptain(Team? team = null)
    {
        // Exclude the current captains from every draw. Cache each captain's SteamID once
        // and use SafeSteamId on candidate predicates to stay safe against disposed refs
        // (captainCt/captainT can be stale from a prior round/map).
        var excludeCtId = captainCt != null ? SafeSteamId(captainCt) : 0;
        var excludeTId = captainT != null ? SafeSteamId(captainT) : 0;

        bool IsDrawable(IPlayer p)
        {
            if (!IsPlayerValid(p)) return false;
            var sid = SafeSteamId(p);
            return (excludeCtId == 0 || sid != excludeCtId)
                && (excludeTId == 0 || sid != excludeTId);
        }

        var everyone = GetPlayers().Where(IsDrawable).ToList();

        var players = team != null
            ? GetPlayersInTeam(team.Value).Where(IsDrawable).ToList()
            : new List<IPlayer>();

        // Map-vote flow lands every player in Spectator after the new map loads, so
        // GetPlayersInTeam(CT/T) is empty during the MapChosen ready burst. Fall back to
        // all valid players so a captain can still be drawn instead of returning null
        // (which would abort StartTeamPickingPhase and reset back to Warmup).
        if (players.Count == 0)
        {
            players = everyone;
        }

        // Prefer humans, and widen past the team pool to find one. warmup.cfg sets
        // sv_human_autojoin_team 1 (Spectators), so in a TestMode staging lobby the humans
        // sit in spec while bots occupy CT/T - a team-scoped draw is then bot-only even
        // though a human is connected, and handing BOTH captaincies to bots makes the pick
        // ladder auto-resolve through the IsBot branch without ever prompting anyone.
        var humans = players.Where(p => !IsBot(p)).ToList();
        if (humans.Count == 0)
            humans = everyone.Where(p => !IsBot(p)).ToList();

        var pool = humans.Count > 0 ? humans : players;
        if (pool.Count == 0)
        {
            logger.LogWarning("PickRandomCaptain: No players available to pick a captain.");
            return null;
        }

        var captainIndex = Random.Shared.Next(pool.Count);
        return pool[captainIndex];
    }

    /// <summary>
    /// Resolves a pick to the player it was made against. Slot first: two players can share a
    /// display name, and name lookup hands both of their buttons to whichever one
    /// <see cref="GetPlayerByName"/> lists first - picking it twice and leaving the other
    /// unpickable for the rest of the ladder.
    /// </summary>
    private IPlayer? ResolvePickTarget(string pickedPlayerName, int pickedSlot)
    {
        if (pickedSlot < 0) return GetPlayerByName(pickedPlayerName);
        return GetPlayers().FirstOrDefault(p => SafePlayerId(p) == pickedSlot);
    }

    /// <summary>
    /// Re-runs the picker-side guards on the game thread, immediately before the roster mutation.
    /// </summary>
    /// <remarks>
    /// Both entry points validate on the caller's thread and defer the mutation a tick, so two
    /// picks landing in one tick both clear that check against an untouched roster.
    /// </remarks>
    private bool CanApplyPickOnGameThread(Team team, IPlayer picked, string caller)
    {
        var state = mixScrimsService.GetCurrentMatchState();
        if (state != MatchState.PickingTeam)
        {
            logger.LogWarning("{Caller}: dropped, match state is {State} (expected PickingTeam).", caller, state);
            return false;
        }

        if (activePickingTeam != team)
        {
            logger.LogWarning("{Caller}: dropped, the active picking team is {Active}, not {Team}.", caller, activePickingTeam, team);
            return false;
        }

        // Slot, not SteamID: every bot reads 0, which collapses the whole bot pool onto one entry.
        var slot = SafePlayerId(picked);
        if (slot < 0)
        {
            logger.LogWarning("{Caller}: dropped, the picked player's slot could not be read.", caller);
            return false;
        }
        if (pickedCtPlayers.Concat(pickedTPlayers).Any(p => SafePlayerId(p) == slot))
        {
            logger.LogWarning("{Caller}: dropped, slot {Slot} is already on a picked roster.", caller, slot);
            return false;
        }

        return true;
    }

    /// <summary>
    /// Assigns the player selected by the CT captain to the CT team.
    /// </summary>
    internal void AssignPickedPlayerToTeamCt(IPlayer captain, string pickedPlayerName, int pickedSlot = -1)
    {
        if (captain is null)
        {
            logger.LogError("AssignPickedPlayerToTeamCt: captain is null");
            return;
        }

        // IMixScrims drivers can call this off the game thread; only PlayerID survives the hop.
        var captainSlot = captain.PlayerID;
        Core.Scheduler.NextTick(() => AssignPickedPlayerToTeamCtOnGameThread(captainSlot, pickedPlayerName, pickedSlot));
    }

    private void AssignPickedPlayerToTeamCtOnGameThread(int captainSlot, string pickedPlayerName, int pickedSlot)
    {
        var captain = Core.PlayerManager.GetPlayer(captainSlot);
        if (captain is null || !IsPlayerValid(captain))
        {
            logger.LogWarning("AssignPickedPlayerToTeamCt: slot {Slot} left before the pick could be applied.", captainSlot);
            return;
        }

        CloseMenuForPlayer(captain);
        var player = ResolvePickTarget(pickedPlayerName, pickedSlot);

        if (player == null || !IsPlayerValid(player))
        {
            logger.LogError("AssignPickedPlayerToTeamCt: picked player is invalid");
            PrintMessageToPlayer(captain, Core.Localizer["error.invalid_player_picked", pickedPlayerName]);
            PromptCaptainToPickPlayer(captain, Team.CT);
            return;
        }

        // Rejected outright rather than re-prompted: re-prompting would hand CT the turn back.
        if (!CanApplyPickOnGameThread(Team.CT, player, nameof(AssignPickedPlayerToTeamCt)))
            return;

        CancelPickTurnTimers();

        pickedCtPlayers.Add(player);
        currentPickIndex++;
        pickOrderMade.Add(Team.CT);
        pickTurnPassPending = true;
        // Raised for bots too (SteamID 0). The roster is already updated above, so a
        // consumer re-reading GetUnpickedPlayerSlots() from this event sees the pool
        // without the pick. Suppressing it for bots left consumer-built pick menus
        // showing already-picked players for the whole phase.
        mixScrimsService.RaisePlayerPickedForTeam(Team.CT, SafeSteamId(player), currentPickIndex);

        if (IsBot(player))
            player.SwitchTeamAsync(Team.CT);
        else
            player.ChangeTeamAsync(Team.CT);

        if (cfg.DetailedLogging)
            logger.LogInformation("AssignPickedPlayerToTeamCt: {CaptainName} picked {PlayerName} for CT team.", captain.Name, player.Name);
        PrintMessageToAllPlayers(Core.Localizer["announcement.team_picking.picked.member.ct", captain.Name, player.Name]);

        if (pickedCtPlayers.Count + pickedTPlayers.Count >= cfg.MinimumReadyPlayers)
        {
            activePickingTeam = null;
            Core.Scheduler.NextTick(() => CompleteTeamPicking());
            return;
        }

        PromptCaptainToPickPlayer(captainT, Team.T);
    }

    /// <summary>
    /// Assigns the player selected by the T captain to the T team.
    /// </summary>
    internal void AssignPickedPlayerToTeamT(IPlayer captain, string pickedPlayerName, int pickedSlot = -1)
    {
        if (captain is null)
        {
            logger.LogError("AssignPickedPlayerToTeamT: captain is null");
            return;
        }

        // Same off-thread driver callers as the CT twin above.
        var captainSlot = captain.PlayerID;
        Core.Scheduler.NextTick(() => AssignPickedPlayerToTeamTOnGameThread(captainSlot, pickedPlayerName, pickedSlot));
    }

    private void AssignPickedPlayerToTeamTOnGameThread(int captainSlot, string pickedPlayerName, int pickedSlot)
    {
        var captain = Core.PlayerManager.GetPlayer(captainSlot);
        if (captain is null || !IsPlayerValid(captain))
        {
            logger.LogWarning("AssignPickedPlayerToTeamT: slot {Slot} left before the pick could be applied.", captainSlot);
            return;
        }

        CloseMenuForPlayer(captain);
        var player = ResolvePickTarget(pickedPlayerName, pickedSlot);

        if (player == null || !IsPlayerValid(player))
        {
            logger.LogError("AssignPickedPlayerToTeamT: picked player is invalid");
            PrintMessageToPlayer(captain, Core.Localizer["error.invalid_player_picked", pickedPlayerName]);
            PromptCaptainToPickPlayer(captain, Team.T);
            return;
        }

        // See the CT twin above.
        if (!CanApplyPickOnGameThread(Team.T, player, nameof(AssignPickedPlayerToTeamT)))
            return;

        CancelPickTurnTimers();

        pickedTPlayers.Add(player);
        currentPickIndex++;
        pickOrderMade.Add(Team.T);
        pickTurnPassPending = true;
        // Raised for bots too — see the CT twin above.
        mixScrimsService.RaisePlayerPickedForTeam(Team.T, SafeSteamId(player), currentPickIndex);

        if (IsBot(player))
            player.SwitchTeamAsync(Team.T);
        else
            player.ChangeTeamAsync(Team.T);

        var currentSession = Core.Menu.GetSession(captain);
        if (currentSession != null)
        {
            currentSession.Close();
        }

        if (cfg.DetailedLogging)
            logger.LogInformation("AssignPickedPlayerToTeamT: {CaptainName} picked {PlayerName} for T team.", captain.Name, player.Name);
        PrintMessageToAllPlayers(Core.Localizer["announcement.team_picking.picked.member.t", captain.Name, player.Name]);

        if (pickedCtPlayers.Count + pickedTPlayers.Count >= cfg.MinimumReadyPlayers)
        {
            activePickingTeam = null;
            Core.Scheduler.NextTick(() => CompleteTeamPicking());
            return;
        }

        PromptCaptainToPickPlayer(captainCt, Team.CT);
    }

    /// <summary>
    /// Moves players to their designated teams before the picking phase begins.
    /// </summary>
    internal void MovePlayersToDesignatedTeamsPrePick()
    {
        if (cfg.DetailedLogging)
            logger.LogInformation("MovePlayersToDesignatedTeamsPrePick");

        var players = GetPlayingPlayers();
        var pickedPlayerIds = new HashSet<int>(pickedCtPlayers.Select(p => p.PlayerID).Concat(pickedTPlayers.Select(p => p.PlayerID)));
        players.RemoveAll(p => pickedPlayerIds.Contains(p.PlayerID));

        if (!cfg.MovePlayersToSpecDuringTeamPicking)
        {
            if (cfg.DetailedLogging)
                logger.LogInformation("MovePlayersToDesignatedTeamsPrePick: Moving players to spec during team picking is disabled in configuration.");
            return;
        }

        isMovingPlayersToTeams = true;

        foreach (var player in players)
        {
            if (IsBot(player))
            {
                if (cfg.DetailedLogging)
                    logger.LogInformation("Player is a bot, skipping move to SPEC");
                continue;
            }

            if (cfg.DetailedLogging)
                logger.LogInformation("Moving {PlayerName} to SPEC", player.Name);
            player.ChangeTeamAsync(Team.Spectator);
        }

        var pickedCtPlayerIds = new HashSet<int>(pickedCtPlayers.Select(p => p.PlayerID));
        // GetPlayers(), not GetPlayingPlayers(): a captain drawn while sitting in Spectator
        // (the TestMode staging default) is on neither CT nor T yet and would never be moved.
        foreach (var player in GetPlayers())
        {
            if (!pickedCtPlayerIds.Contains(player.PlayerID))
                continue;

            if (cfg.DetailedLogging)
                logger.LogInformation("Moving {PlayerName} to CT", player.Name);
            if (IsBot(player))
                player.SwitchTeamAsync(Team.CT);
            else
                player.ChangeTeamAsync(Team.CT);
        }

        var pickedTPlayerIds = new HashSet<int>(pickedTPlayers.Select(p => p.PlayerID));
        foreach (var player in GetPlayers())
        {
            if (!pickedTPlayerIds.Contains(player.PlayerID))
                continue;

            if (cfg.DetailedLogging)
                logger.LogInformation("Moving {PlayerName} to T", player.Name);
            if (IsBot(player))
                player.SwitchTeamAsync(Team.T);
            else
                player.ChangeTeamAsync(Team.T);
        }

        isMovingPlayersToTeams = false;
    }
}
