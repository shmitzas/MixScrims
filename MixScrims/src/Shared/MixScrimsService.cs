using Microsoft.Extensions.Logging;
using MixScrims.Contract;
using SwiftlyS2.Shared.Players;

namespace MixScrims;

public class MixScrimsService : IMixScrims
{
    MixScrims _mixScrims {  get; set; }

    public MixScrimsService(MixScrims mixScrims)
    {
        _mixScrims = mixScrims;
    }

    // =========================================================================
    // Events (v2.0.0+)
    // =========================================================================
    //
    // Backing storage for every event on IMixScrims. Firing goes through the
    // Raise* helpers below so plugin code doesn't have to worry about null
    // subscriber lists, and every raise is wrapped in try/catch so a
    // misbehaving subscriber can't crash the state machine.

    public event Action<MatchState, MatchState>? MatchStateChanged;
    public event Action<PluginState, PluginState>? PluginStateChanged;
    public event Action<ulong, bool>? PlayerReadyChanged;
    public event Action<Team, ulong>? CaptainAssigned;
    public event Action<Team, ulong>? CaptainRemoved;
    public event Action<Team, int>? CaptainAssignedBySlot;
    public event Action<Team, int>? CaptainRemovedBySlot;
    public event Action<Team>? TeamPickingStarted;
    public event Action<Team, ulong, int>? PlayerPickedForTeam;
    public event Action<IReadOnlyList<string>, int>? MapVotingStarted;
    public event Action<ulong, string, string?>? MapVoteCast;
    public event Action<string, int>? MapVotingEnded;
    public event Action? KnifeRoundStarted;
    public event Action<Team>? KnifeRoundWon;
    public event Action<ulong>? PickingStartingSideStarted;
    public event Action<Team>? StartingSideChosen;
    public event Action<Team, int>? TimeoutStarted;
    public event Action<int>? TimeoutTick;
    public event Action<Team>? TimeoutEnded;
    public event Action<Team>? TimeoutVoteStarted;
    public event Action<ulong, bool, Team>? TimeoutVoteCast;
    public event Action<Team, bool>? TimeoutVoteResult;
    public event Action<Team>? SurrenderVoteStarted;
    public event Action<ulong, bool, Team>? SurrenderVoteCast;
    public event Action<Team, bool>? SurrenderVoteResult;
    public event Action<Team, ulong, ulong>? VoteKickStarted;
    public event Action<VoteKickCastEventArgs>? VoteKickCast;
    public event Action<Team, bool>? VoteKickResult;
    public event Action<Team, int, int>? MatchEnded;
    public event Action<ulong, Team?>? CaptainMenuRequested;
    public event Action<ulong, Team?>? VolunteerCaptainMenuRequested;
    public event Action<ulong>? MapVoteMenuRequested;

    // -- Raise* helpers ------------------------------------------------------
    //
    // Called from state-machine chokepoints inside the plugin. Each wraps the
    // invocation in try/catch — a subscriber that throws logs a warning and
    // the state machine continues. Null subscribers are a no-op.

    internal void RaiseMatchStateChanged(MatchState oldState, MatchState newState) => SafeInvoke(nameof(MatchStateChanged), MatchStateChanged, oldState, newState);
    internal void RaisePluginStateChanged(PluginState oldState, PluginState newState) => SafeInvoke(nameof(PluginStateChanged), PluginStateChanged, oldState, newState);
    internal void RaisePlayerReadyChanged(ulong steamId, bool isReady) => SafeInvoke(nameof(PlayerReadyChanged), PlayerReadyChanged, steamId, isReady);
    internal void RaiseCaptainAssigned(Team team, ulong steamId) => SafeInvoke(nameof(CaptainAssigned), CaptainAssigned, team, steamId);
    internal void RaiseCaptainRemoved(Team team, ulong oldSteamId) => SafeInvoke(nameof(CaptainRemoved), CaptainRemoved, team, oldSteamId);
    internal void RaiseCaptainAssignedBySlot(Team team, int slot) => SafeInvoke(nameof(CaptainAssignedBySlot), CaptainAssignedBySlot, team, slot);
    internal void RaiseCaptainRemovedBySlot(Team team, int oldSlot) => SafeInvoke(nameof(CaptainRemovedBySlot), CaptainRemovedBySlot, team, oldSlot);
    internal void RaiseTeamPickingStarted(Team startingTeam) => SafeInvoke(nameof(TeamPickingStarted), TeamPickingStarted, startingTeam);
    internal void RaisePlayerPickedForTeam(Team team, ulong pickedSteamId, int pickIndex) => SafeInvoke(nameof(PlayerPickedForTeam), PlayerPickedForTeam, team, pickedSteamId, pickIndex);
    internal void RaiseMapVotingStarted(IReadOnlyList<string> mapDisplayNames, int deadlineSeconds) => SafeInvoke(nameof(MapVotingStarted), MapVotingStarted, mapDisplayNames, deadlineSeconds);
    internal void RaiseMapVoteCast(ulong steamId, string mapDisplayName, string? previousMapDisplayName) => SafeInvoke(nameof(MapVoteCast), MapVoteCast, steamId, mapDisplayName, previousMapDisplayName);
    internal void RaiseMapVotingEnded(string winningMapDisplayName, int winningVoteCount) => SafeInvoke(nameof(MapVotingEnded), MapVotingEnded, winningMapDisplayName, winningVoteCount);
    internal void RaiseKnifeRoundStarted() => SafeInvoke(nameof(KnifeRoundStarted), KnifeRoundStarted);
    internal void RaiseKnifeRoundWon(Team winningTeam) => SafeInvoke(nameof(KnifeRoundWon), KnifeRoundWon, winningTeam);
    internal void RaisePickingStartingSideStarted(ulong winningCaptainSteamId) => SafeInvoke(nameof(PickingStartingSideStarted), PickingStartingSideStarted, winningCaptainSteamId);
    internal void RaiseStartingSideChosen(Team keepSide) => SafeInvoke(nameof(StartingSideChosen), StartingSideChosen, keepSide);
    internal void RaiseTimeoutStarted(Team team, int durationSeconds) => SafeInvoke(nameof(TimeoutStarted), TimeoutStarted, team, durationSeconds);
    internal void RaiseTimeoutTick(int remainingSeconds) => SafeInvoke(nameof(TimeoutTick), TimeoutTick, remainingSeconds);
    internal void RaiseTimeoutEnded(Team team) => SafeInvoke(nameof(TimeoutEnded), TimeoutEnded, team);
    internal void RaiseTimeoutVoteStarted(Team team) => SafeInvoke(nameof(TimeoutVoteStarted), TimeoutVoteStarted, team);
    internal void RaiseTimeoutVoteCast(ulong steamId, bool voteYes, Team team) => SafeInvoke(nameof(TimeoutVoteCast), TimeoutVoteCast, steamId, voteYes, team);
    internal void RaiseTimeoutVoteResult(Team team, bool passed) => SafeInvoke(nameof(TimeoutVoteResult), TimeoutVoteResult, team, passed);
    internal void RaiseSurrenderVoteStarted(Team team) => SafeInvoke(nameof(SurrenderVoteStarted), SurrenderVoteStarted, team);
    internal void RaiseSurrenderVoteCast(ulong steamId, bool voteYes, Team team) => SafeInvoke(nameof(SurrenderVoteCast), SurrenderVoteCast, steamId, voteYes, team);
    internal void RaiseSurrenderVoteResult(Team team, bool passed) => SafeInvoke(nameof(SurrenderVoteResult), SurrenderVoteResult, team, passed);
    internal void RaiseVoteKickStarted(Team team, ulong targetSteamId, ulong initiatorSteamId) => SafeInvoke(nameof(VoteKickStarted), VoteKickStarted, team, targetSteamId, initiatorSteamId);
    internal void RaiseVoteKickCast(VoteKickCastEventArgs args) => SafeInvoke(nameof(VoteKickCast), VoteKickCast, args);
    internal void RaiseVoteKickResult(Team team, bool passed) => SafeInvoke(nameof(VoteKickResult), VoteKickResult, team, passed);
    internal void RaiseMatchEnded(Team winningTeam, int ctScore, int tScore) => SafeInvoke(nameof(MatchEnded), MatchEnded, winningTeam, ctScore, tScore);
    internal void RaiseCaptainMenuRequested(ulong steamId, Team? side) => SafeInvoke(nameof(CaptainMenuRequested), CaptainMenuRequested, steamId, side);
    internal void RaiseVolunteerCaptainMenuRequested(ulong steamId, Team? side) => SafeInvoke(nameof(VolunteerCaptainMenuRequested), VolunteerCaptainMenuRequested, steamId, side);
    internal void RaiseMapVoteMenuRequested(ulong steamId) => SafeInvoke(nameof(MapVoteMenuRequested), MapVoteMenuRequested, steamId);

    private void SafeInvoke(string eventName, Action? handler)
    {
        if (handler == null) return;
        try { handler.Invoke(); }
        catch (Exception ex) { _mixScrims.logger?.LogWarning(ex, "MixScrims event handler for {Event} threw.", eventName); }
    }
    private void SafeInvoke<T1>(string eventName, Action<T1>? handler, T1 a1)
    {
        if (handler == null) return;
        try { handler.Invoke(a1); }
        catch (Exception ex) { _mixScrims.logger?.LogWarning(ex, "MixScrims event handler for {Event} threw.", eventName); }
    }
    private void SafeInvoke<T1, T2>(string eventName, Action<T1, T2>? handler, T1 a1, T2 a2)
    {
        if (handler == null) return;
        try { handler.Invoke(a1, a2); }
        catch (Exception ex) { _mixScrims.logger?.LogWarning(ex, "MixScrims event handler for {Event} threw.", eventName); }
    }
    private void SafeInvoke<T1, T2, T3>(string eventName, Action<T1, T2, T3>? handler, T1 a1, T2 a2, T3 a3)
    {
        if (handler == null) return;
        try { handler.Invoke(a1, a2, a3); }
        catch (Exception ex) { _mixScrims.logger?.LogWarning(ex, "MixScrims event handler for {Event} threw.", eventName); }
    }

    // =========================================================================
    // Snapshot queries (v2.0.0+)
    // =========================================================================

    public IReadOnlyList<ulong> GetReadyPlayers()
    {
        // Identity is captured at !ready time, so liveness is what keeps an unpurged entry out.
        return _mixScrims.readyPlayers
            .Where(e => _mixScrims.IsPlayerConnected(e.Player))
            .Select(e => e.SteamId)
            .ToList();
    }

    public bool IsPlayerReady(ulong steamId)
    {
        if (steamId == 0) return false;
        return _mixScrims.readyPlayers.Any(e => e.SteamId == steamId && _mixScrims.IsPlayerConnected(e.Player));
    }

    public int GetMinimumReadyPlayers() => _mixScrims.cfg.MinimumReadyPlayers;
    public int GetEffectiveReadyCount() => _mixScrims.GetEffectiveReadyCount();
    public int GetPlayersRequiredToStart() => _mixScrims.GetNumberOfPlayersRequiredToStart();
    public bool GetRequireAllConnectedPlayersToBeReady() => _mixScrims.cfg.RequireAllConnectedPlayersToBeReady;

    public ulong? GetCtCaptain()
    {
        var c = _mixScrims.captainCt;
        if (c == null || !_mixScrims.IsPlayerValid(c)) return null;
        try { return c.SteamID; } catch { return null; }
    }

    public ulong? GetTCaptain()
    {
        var c = _mixScrims.captainT;
        if (c == null || !_mixScrims.IsPlayerValid(c)) return null;
        try { return c.SteamID; } catch { return null; }
    }

    // Bots all read SteamID 0, so these are the only reads that can name a bot captain.
    public int? GetCtCaptainSlot() => CaptainSlotOf(_mixScrims.captainCt);

    public int? GetTCaptainSlot() => CaptainSlotOf(_mixScrims.captainT);

    private int? CaptainSlotOf(IPlayer? captain)
    {
        if (captain == null || !_mixScrims.IsPlayerValid(captain)) return null;
        var slot = SafePlayerId(captain);
        return slot < 0 ? null : slot;
    }

    public string GetCtTeamName() => _mixScrims.ctTeamNameOverride ?? "COUNTER-TERRORISTS";
    public string GetTTeamName() => _mixScrims.tTeamNameOverride ?? "TERRORISTS";

    public (int Ct, int T) GetMatchScore()
    {
        try
        {
            var m = MixScrims.Core.Game.MatchData;
            return (m.CTScoreTotal, m.TerroristScoreTotal);
        }
        catch (Exception ex)
        {
            if (_mixScrims.cfg.DetailedLogging)
                _mixScrims.logger?.LogDebug(ex, "GetMatchScore: MatchData unavailable, returning (0, 0).");
            return (0, 0);
        }
    }

    public IReadOnlyDictionary<string, int> GetMapVoteTallies()
    {
        // Indexed, not foreach: a consumer reading mid-count gets a stale tally, not a throw.
        var result = new Dictionary<string, int>(StringComparer.Ordinal);
        var votedMaps = _mixScrims.votedMaps;
        for (var i = 0; i < votedMaps.Count; i++)
        {
            VotedMap v;
            try { v = votedMaps[i]; }
            catch (ArgumentOutOfRangeException) { break; }
            var label = v?.Map?.Label;
            if (string.IsNullOrEmpty(label)) continue;
            result[label] = v!.Votes;
        }
        return result;
    }

    public IReadOnlyList<string> GetVoteableMapDisplayNames()
    {
        var names = _mixScrims.currentVoteMapNames;
        if (names == null || names.Count == 0) return Array.Empty<string>();

        var result = new List<string>(names.Count);
        for (var i = 0; i < names.Count; i++)
        {
            try { result.Add(names[i]); }
            catch (ArgumentOutOfRangeException) { break; }
        }
        return result;
    }

    public IReadOnlyList<MapPoolEntry> GetConfiguredMapPool()
    {
        // Deliberately not GetMapsToVote(): that drops already-played maps, where this is the
        // whole pool with the filtering left to the caller.
        var maps = _mixScrims.mapsConfig.Maps;
        if (maps == null || maps.Count == 0) return Array.Empty<MapPoolEntry>();

        var result = new List<MapPoolEntry>(maps.Count);
        foreach (var m in maps)
        {
            // Same projection as the map menus' row tags, so the two cannot drift.
            if (m?.ToPoolEntry() is { } entry)
                result.Add(entry);
        }
        return result;
    }

    public int GetMapVoteSecondsRemaining()
    {
        var deadline = _mixScrims.mapVoteDeadline;
        if (deadline == null) return 0;
        var remaining = (int)Math.Ceiling((deadline.Value - DateTime.UtcNow).TotalSeconds);
        return remaining < 0 ? 0 : remaining;
    }

    public string? GetPlayerMapVote(ulong steamId)
    {
        if (steamId == 0) return null;
        var player = _mixScrims.GetPlayerBySteamId(steamId);
        if (player == null) return null;
        var pid = player.PlayerID;
        foreach (var v in _mixScrims.votedMaps)
        {
            if (v.VotedBy.Contains(pid))
                return v.Map?.Label;
        }
        return null;
    }

    public Team? GetActivePickingTeam() => _mixScrims.activePickingTeam;
    public bool IsTeamPickingFinalized() => _mixScrims.teamPickingFinalized;
    public IReadOnlyList<ulong> GetUnpickedPlayers()
    {
        if (_mixScrims.MatchState != MatchState.PickingTeam)
            return Array.Empty<ulong>();

        var pickedIds = new HashSet<ulong>();
        foreach (var p in _mixScrims.pickedCtPlayers) { var sid = _mixScrims.SafeSteamId(p); if (sid != 0) pickedIds.Add(sid); }
        foreach (var p in _mixScrims.pickedTPlayers) { var sid = _mixScrims.SafeSteamId(p); if (sid != 0) pickedIds.Add(sid); }

        var result = new List<ulong>();
        foreach (var p in _mixScrims.GetPlayers())
        {
            if (!_mixScrims.IsPlayerValid(p)) continue;
            ulong sid;
            try { sid = p.SteamID; } catch { continue; }
            if (sid == 0) continue;
            if (!pickedIds.Contains(sid)) result.Add(sid);
        }
        return result;
    }

    public IReadOnlyList<int> GetUnpickedPlayerSlots()
    {
        if (_mixScrims.MatchState != MatchState.PickingTeam)
            return Array.Empty<int>();

        // Slot-keyed so bots (SteamID 0) survive the filter — MixScrims' own
        // pick menu lists them, so a consumer-built menu must too.
        var pickedSlots = new HashSet<int>();
        foreach (var p in _mixScrims.pickedCtPlayers.Concat(_mixScrims.pickedTPlayers))
        {
            var slot = SafePlayerId(p);
            if (slot >= 0) pickedSlots.Add(slot);
        }

        var result = new List<int>();
        foreach (var p in _mixScrims.GetPlayers())
        {
            if (!_mixScrims.IsPlayerValid(p)) continue;
            var slot = SafePlayerId(p);
            if (slot < 0 || pickedSlots.Contains(slot)) continue;
            result.Add(slot);
        }
        return result;
    }
    public int GetCurrentPickIndex() => _mixScrims.currentPickIndex;

    public int GetActiveTimeoutRemainingSeconds()
    {
        // Mirror the tick-driven counter maintained by BroadcastRemainingTimeoutTime.
        return _mixScrims.activeTimeoutRemainingSeconds;
    }
    public Team? GetActiveTimeoutTeam() => _mixScrims.activeTimeoutTeam;
    public int GetRemainingTimeoutsCt() => _mixScrims.timeoutCountCt;
    public int GetRemainingTimeoutsT() => _mixScrims.timeoutCountT;

    public ulong? GetVoteKickTargetCt() => ResolveVoteKickTarget(Team.CT);
    public ulong? GetVoteKickTargetT() => ResolveVoteKickTarget(Team.T);
    public ulong? GetVoteKickTargetServerWide() => ResolveVoteKickTarget(Team.None);

    private ulong? ResolveVoteKickTarget(Team team)
    {
        var t = _mixScrims.GetVoteKickSlot(team).Target;
        if (t == null || !_mixScrims.IsPlayerValid(t)) return null;
        try { return t.SteamID; } catch { return null; }
    }

    private static (int Yes, int Cast, int Eligible) ToTally(VoteKickSlot slot) =>
        (slot.YesCount, slot.TotalVotesCast, slot.EligibleVotes);

    public (int Yes, int Cast, int Eligible) GetVoteKickTallyCt() => ToTally(_mixScrims.GetVoteKickSlot(Team.CT));
    public (int Yes, int Cast, int Eligible) GetVoteKickTallyT() => ToTally(_mixScrims.GetVoteKickSlot(Team.T));
    public (int Yes, int Cast, int Eligible) GetVoteKickTallyServerWide() => ToTally(_mixScrims.GetVoteKickSlot(Team.None));

    public void SetServerWideVoteKick(bool enabled)
    {
        _mixScrims.serverWideVoteKick = enabled;
        if (_mixScrims.cfg.DetailedLogging)
            _mixScrims.logger?.LogInformation("SetServerWideVoteKick: {Enabled}", enabled);
    }
    public bool IsServerWideVoteKick() => _mixScrims.serverWideVoteKick;

    public Team? GetActiveSurrenderVoteTeam() => _mixScrims.isSurrenderVoteInProgress ? _mixScrims.surrenderVoteTeam : (Team?)null;
    public (int Yes, int Cast, int Eligible) GetSurrenderVoteTally()
    {
        if (!_mixScrims.isSurrenderVoteInProgress) return (0, 0, 0);
        return (
            _mixScrims.surrenderVoteYesCount,
            _mixScrims.surrenderVoteYesCount + _mixScrims.surrenderVoteNoCount,
            // Not surrenderTotalEligibleVotes: that excludes the caller while Yes and Cast carry
            // their implicit yes, so Cast reached Eligible a whole vote early.
            _mixScrims.SurrenderRequiredVotes());
    }

    // =========================================================================
    // Menu renderer reads (v2.10.0+)
    // =========================================================================

    public IReadOnlyList<Team> GetPickOrder() => _mixScrims.BuildPickOrder();
    public int GetPickTimeoutSeconds() => Math.Max(0, _mixScrims.cfg.PickTimeoutSeconds);
    // StopOnMapChange cancels the pick timer but leaves its deadline set.
    public int GetPickSecondsRemaining() =>
        _mixScrims.pickTimeoutTimer is { IsCancellationRequested: false } ? SecondsUntil(_mixScrims.pickTimeoutDeadline) : 0;
    public IReadOnlyList<int> GetPickedCtPlayerSlots() => SafePlayerIds(_mixScrims.pickedCtPlayers);
    public IReadOnlyList<int> GetPickedTPlayerSlots() => SafePlayerIds(_mixScrims.pickedTPlayers);

    public Team? GetKnifeRoundWinner() =>
        _mixScrims.MatchState == MatchState.PickingStartingSide ? _mixScrims.knifeRoundWinner : null;

    public int GetStartingSideSecondsRemaining() =>
        _mixScrims.MatchState == MatchState.PickingStartingSide && !_mixScrims.startingSideCommitted
            ? SecondsUntil(_mixScrims.startingSideDeadline)
            : 0;

    public (int Switch, int Stay, int Eligible) GetStartingSideVoteTally() => _mixScrims.CountStartingSideVotes();

    public Team? GetActiveTimeoutVoteTeam() => _mixScrims.isTimeoutVoteInProgress ? _mixScrims.timeoutVoteTeam : null;

    public (int Yes, int Cast, int Eligible) GetTimeoutVoteTally()
    {
        if (!_mixScrims.isTimeoutVoteInProgress) return (0, 0, 0);
        return (
            _mixScrims.timeoutVoteYesCount,
            _mixScrims.timeoutVoteYesCount + _mixScrims.timeoutVoteNoCount,
            // Yes votes needed, for the reason GetSurrenderVoteTally gives.
            _mixScrims.TimeoutRequiredVotes());
    }

    public int GetTimeoutVoteSecondsRemaining() =>
        _mixScrims.isTimeoutVoteInProgress ? SecondsUntil(_mixScrims.timeoutVoteDeadline) : 0;

    public ulong? GetTimeoutVoteCaller() =>
        _mixScrims.isTimeoutVoteInProgress && _mixScrims.timeoutVoteCallerSteamId != 0 ? _mixScrims.timeoutVoteCallerSteamId : null;

    public int GetSurrenderVoteSecondsRemaining() =>
        _mixScrims.isSurrenderVoteInProgress ? SecondsUntil(_mixScrims.surrenderVoteDeadline) : 0;

    public ulong? GetSurrenderVoteCaller() =>
        _mixScrims.isSurrenderVoteInProgress && _mixScrims.surrenderVoteCallerSteamId != 0 ? _mixScrims.surrenderVoteCallerSteamId : null;

    public int GetVoteKickSecondsRemaining(Team team) =>
        OpenVoteKickSlot(team) is { } slot ? SecondsUntil(slot.Deadline) : 0;

    public ulong? GetVoteKickCaller(Team team) =>
        OpenVoteKickSlot(team) is { CallerSteamId: not 0 } slot ? slot.CallerSteamId : null;

    /// <summary>The open vote kick for CT, T or <see cref="Team.None"/> (server-wide), or null.</summary>
    private VoteKickSlot? OpenVoteKickSlot(Team team)
    {
        // GetVoteKickSlot maps every other team onto the server-wide slot.
        if (team is not (Team.CT or Team.T or Team.None)) return null;
        var slot = _mixScrims.GetVoteKickSlot(team);
        return slot.InProgress ? slot : null;
    }

    private static int SecondsUntil(DateTime? deadline)
    {
        if (deadline is not { } d) return 0;
        var remaining = (int)Math.Ceiling((d - DateTime.UtcNow).TotalSeconds);
        return remaining < 0 ? 0 : remaining;
    }

    public string GetLocalizedString(ulong steamId, string key, params object[] args)
    {
        if (string.IsNullOrEmpty(key)) return string.Empty;
        try
        {
            if (steamId != 0)
            {
                var player = _mixScrims.GetPlayerBySteamId(steamId);
                if (player != null && _mixScrims.IsPlayerValid(player))
                {
                    var loc = MixScrims.Core.Translation.GetPlayerLocalizer(player);
                    return args is { Length: > 0 } ? loc[key, args] : loc[key];
                }
            }
            return args is { Length: > 0 } ? MixScrims.Core.Localizer[key, args] : MixScrims.Core.Localizer[key];
        }
        catch (Exception ex)
        {
            _mixScrims.logger?.LogWarning(ex, "GetLocalizedString: failed to resolve key {Key} for {SteamId}.", key, steamId);
            return key;
        }
    }

    // =========================================================================
    // Presentation suppression (v2.0.0+)
    // =========================================================================

    public void SetBuiltInMenusSuppressed(bool suppressed)
    {
        _mixScrims.suppressBuiltInMenus = suppressed;
        if (_mixScrims.cfg.DetailedLogging)
            _mixScrims.logger?.LogInformation("SetBuiltInMenusSuppressed: {Suppressed}", suppressed);
    }
    public void SetBuiltInCenterHtmlSuppressed(bool suppressed)
    {
        _mixScrims.suppressBuiltInCenterHtml = suppressed;
        if (_mixScrims.cfg.DetailedLogging)
            _mixScrims.logger?.LogInformation("SetBuiltInCenterHtmlSuppressed: {Suppressed}", suppressed);
    }
    public void SetFaceitLikeDamageControlSuppressed(bool suppressed)
    {
        _mixScrims.suppressFaceitLikeDamageControl = suppressed;
        if (_mixScrims.cfg.DetailedLogging)
            _mixScrims.logger?.LogInformation("SetFaceitLikeDamageControlSuppressed: {Suppressed}", suppressed);
    }
    public bool AreBuiltInMenusSuppressed() => _mixScrims.suppressBuiltInMenus;
    public bool IsBuiltInCenterHtmlSuppressed() => _mixScrims.suppressBuiltInCenterHtml;
    public bool IsFaceitLikeDamageControlSuppressed() => _mixScrims.suppressFaceitLikeDamageControl;

    // =========================================================================
    // Flow control
    // =========================================================================

    public void SetPhaseProgressionHeld(bool held)
    {
        _mixScrims.phaseProgressionHeldByPanel = false;
        _mixScrims.phaseProgressionHeld = held;
        // Ungated: this silences every phase transition, so it must surface without DetailedLogging.
        _mixScrims.logger?.LogInformation("SetPhaseProgressionHeld: {Held}", held);
    }

    public bool IsPhaseProgressionHeld() => _mixScrims.phaseProgressionHeld;

    public void SetNextPickingTeam(Team? team)
    {
        if (team is { } t && t != Team.CT && t != Team.T)
        {
            _mixScrims.logger?.LogWarning("SetNextPickingTeam: ignored, {Team} is not a picking team.", t);
            return;
        }

        Volatile.Write(
            ref _mixScrims.nextPickingTeamOverride,
            team is { } picked ? (int)picked : MixScrims.NoPickingTeamOverride);

        if (_mixScrims.cfg.DetailedLogging)
            _mixScrims.logger?.LogInformation("SetNextPickingTeam: {Team}", team?.ToString() ?? "cleared");
    }

    public Team? GetNextPickingTeam()
    {
        var raw = Volatile.Read(ref _mixScrims.nextPickingTeamOverride);
        return raw == MixScrims.NoPickingTeamOverride ? null : (Team)raw;
    }

    // =========================================================================
    // Config value getters (v2.0.0+)
    // =========================================================================

    public bool GetCaptainsEnabled() => !_mixScrims.cfg.DisableCaptains;

    public ulong? GetStartingSidePicker()
    {
        // Null for captains-disabled (the winning team votes instead) and for a
        // bot picker (SteamID 0), which MixScrims resolves automatically.
        if (_mixScrims.cfg.DisableCaptains) return null;
        if (_mixScrims.winnerCaptain is not { } captain) return null;
        var sid = _mixScrims.SafeSteamId(captain);
        return sid == 0 ? null : sid;
    }
    public bool GetSkipTeamPickingEnabled() => _mixScrims.cfg.SkipTeamPicking;
    public bool GetKnifeRoundEnabled() => _mixScrims.KnifeRoundEnabled;
    public bool GetSkipMapVotingEnabled() => _mixScrims.cfg.SkipMapVoting;
    public bool GetAllowVolunteerCaptainsEnabled() => _mixScrims.cfg.AllowVolunteerCaptains;
    public int GetTimeoutDurationSeconds() => _mixScrims.cfg.TimeoutDurationSeconds;
    public int GetTotalTimeoutsPerTeam() => _mixScrims.cfg.Timeouts;
    public int GetDefaultVoteTimeSeconds() => _mixScrims.cfg.DefaultVoteTimeSeconds;

    // =========================================================================
    // Match flow drivers (v2.1.0+)
    // =========================================================================
    //
    // Guarded pass-throughs to the same internal handlers the built-in menu
    // buttons invoke, so the downstream pipeline (tallies, events, phase
    // progression) is identical. Authority stays inside MixScrims: nothing here
    // re-implements or bypasses the handler's own validation — these guards only
    // reject calls the built-in UI could never have produced.

    public void CastMapVote(ulong steamId, string mapDisplayName)
    {
        if (!_mixScrims.MapVoteIsOpen)
        {
            _mixScrims.logger?.LogWarning("CastMapVote: ignored, no map vote is open (state is {State}).", _mixScrims.MatchState);
            return;
        }
        if (string.IsNullOrWhiteSpace(mapDisplayName))
        {
            _mixScrims.logger?.LogWarning("CastMapVote: ignored, map display name is empty.");
            return;
        }

        var player = ResolveConnectedPlayer(steamId, nameof(CastMapVote));
        if (player == null) return;

        // RegisterMapVoteByName would otherwise accept any map in maps.jsonc, including ones
        // DisallowVotePreviousMaps excluded.
        var isVotable = _mixScrims.currentVoteMapNames
            .Any(n => string.Equals(n, mapDisplayName, StringComparison.OrdinalIgnoreCase));
        if (!isVotable)
        {
            _mixScrims.logger?.LogWarning("CastMapVote: ignored, {Map} is not up for vote.", mapDisplayName);
            return;
        }

        _mixScrims.RegisterMapVoteByName(player, mapDisplayName);
    }

    public void CastTimeoutVote(ulong steamId, bool voteYes)
    {
        if (!_mixScrims.isTimeoutVoteInProgress)
        {
            _mixScrims.logger?.LogWarning("CastTimeoutVote: ignored, no timeout vote is open.");
            return;
        }

        var player = ResolveConnectedPlayer(steamId, nameof(CastTimeoutVote));
        if (player == null) return;

        if (!IsPlayerOnTeam(player, _mixScrims.timeoutVoteTeam))
        {
            _mixScrims.logger?.LogWarning("CastTimeoutVote: ignored, {SteamId} is not on the voting team {Team}.", steamId, _mixScrims.timeoutVoteTeam);
            return;
        }
        if (_mixScrims.timeoutVoters.Contains(steamId))
        {
            _mixScrims.logger?.LogWarning("CastTimeoutVote: ignored, {SteamId} already voted.", steamId);
            return;
        }

        _mixScrims.HandleTimeoutVote(player, voteYes ? "Yes" : "No");
    }

    public void CastSurrenderVote(ulong steamId, bool voteYes)
    {
        if (!_mixScrims.isSurrenderVoteInProgress)
        {
            _mixScrims.logger?.LogWarning("CastSurrenderVote: ignored, no surrender vote is open.");
            return;
        }

        var player = ResolveConnectedPlayer(steamId, nameof(CastSurrenderVote));
        if (player == null) return;

        if (!IsPlayerOnTeam(player, _mixScrims.surrenderVoteTeam))
        {
            _mixScrims.logger?.LogWarning("CastSurrenderVote: ignored, {SteamId} is not on the voting team {Team}.", steamId, _mixScrims.surrenderVoteTeam);
            return;
        }
        if (_mixScrims.surrenderVoters.Contains(steamId))
        {
            _mixScrims.logger?.LogWarning("CastSurrenderVote: ignored, {SteamId} already voted.", steamId);
            return;
        }

        _mixScrims.HandleSurrenderVote(player, voteYes ? "Yes" : "No");
    }

    public void CastVoteKickVote(ulong steamId, Team team, bool voteYes)
    {
        var serverWide = MixScrims.IsServerWideVoteKey(team);
        if (team != Team.CT && team != Team.T && !serverWide)
        {
            _mixScrims.logger?.LogWarning("CastVoteKickVote: ignored, unsupported team {Team}.", team);
            return;
        }

        if (!_mixScrims.GetVoteKickSlot(team).InProgress)
        {
            _mixScrims.logger?.LogWarning("CastVoteKickVote: ignored, no {Team} vote kick is open.", team);
            return;
        }

        var player = ResolveConnectedPlayer(steamId, nameof(CastVoteKickVote));
        if (player == null) return;

        // A server-wide vote has no roster to belong to; the electorate is the whole server.
        if (!serverWide && !IsPlayerOnTeam(player, team))
        {
            _mixScrims.logger?.LogWarning("CastVoteKickVote: ignored, {SteamId} is not on team {Team}.", steamId, team);
            return;
        }

        // HandleVoteKickVote owns the already-voted check via the slot's voter set.
        _mixScrims.HandleVoteKickVote(player, team, voteYes);
    }

    public void PickPlayerForTeam(ulong captainSteamId, ulong pickedSteamId)
    {
        if (_mixScrims.MatchState != MatchState.PickingTeam)
        {
            _mixScrims.logger?.LogWarning("PickPlayerForTeam: ignored, match state is {State} (expected PickingTeam).", _mixScrims.MatchState);
            return;
        }

        var activeTeam = _mixScrims.activePickingTeam;
        if (activeTeam == null)
        {
            _mixScrims.logger?.LogWarning("PickPlayerForTeam: ignored, no team is currently picking.");
            return;
        }

        var expectedCaptain = activeTeam == Team.CT ? _mixScrims.captainCt : _mixScrims.captainT;
        if (expectedCaptain == null || _mixScrims.SafeSteamId(expectedCaptain) != captainSteamId)
        {
            _mixScrims.logger?.LogWarning("PickPlayerForTeam: ignored, {SteamId} is not the active {Team} picker.", captainSteamId, activeTeam);
            return;
        }

        var picked = ResolveConnectedPlayer(pickedSteamId, nameof(PickPlayerForTeam));
        if (picked == null) return;

        if (_mixScrims.pickedCtPlayers.Any(p => _mixScrims.SafeSteamId(p) == pickedSteamId)
            || _mixScrims.pickedTPlayers.Any(p => _mixScrims.SafeSteamId(p) == pickedSteamId))
        {
            _mixScrims.logger?.LogWarning("PickPlayerForTeam: ignored, {SteamId} has already been picked.", pickedSteamId);
            return;
        }

        // Slot-keyed from here on, so a duplicate name can no longer misroute the pick.
        var pickedName = picked.Name ?? string.Empty;
        var pickedSlot = SafePlayerId(picked);

        if (activeTeam == Team.CT)
            _mixScrims.AssignPickedPlayerToTeamCt(expectedCaptain, pickedName, pickedSlot);
        else
            _mixScrims.AssignPickedPlayerToTeamT(expectedCaptain, pickedName, pickedSlot);
    }

    public void PickPlayerForTeamBySlot(ulong captainSteamId, int pickedSlot)
    {
        if (!TryResolveActivePicker(captainSteamId, nameof(PickPlayerForTeamBySlot), out var activeTeam, out var expectedCaptain))
            return;

        IPlayer? picked;
        try { picked = MixScrims.Core.PlayerManager.GetPlayer(pickedSlot); }
        catch (Exception ex)
        {
            _mixScrims.logger?.LogWarning(ex, "PickPlayerForTeamBySlot: slot {Slot} lookup threw.", pickedSlot);
            return;
        }

        if (picked == null || !_mixScrims.IsPlayerValid(picked))
        {
            _mixScrims.logger?.LogWarning("PickPlayerForTeamBySlot: ignored, no valid player in slot {Slot}.", pickedSlot);
            return;
        }

        // Bots share SteamID 0, so identity here is the slot — compare slots, not SteamIDs.
        if (_mixScrims.pickedCtPlayers.Concat(_mixScrims.pickedTPlayers).Any(p => SafePlayerId(p) == pickedSlot))
        {
            _mixScrims.logger?.LogWarning("PickPlayerForTeamBySlot: ignored, slot {Slot} has already been picked.", pickedSlot);
            return;
        }

        var pickedName = picked.Name ?? string.Empty;

        if (activeTeam == Team.CT)
            _mixScrims.AssignPickedPlayerToTeamCt(expectedCaptain, pickedName, pickedSlot);
        else
            _mixScrims.AssignPickedPlayerToTeamT(expectedCaptain, pickedName, pickedSlot);
    }

    /// <summary>Shared state + active-picker guard for both PickPlayerForTeam overloads.</summary>
    private bool TryResolveActivePicker(ulong captainSteamId, string caller, out Team activeTeam, out IPlayer expectedCaptain)
    {
        activeTeam = default;
        expectedCaptain = default!;

        if (_mixScrims.MatchState != MatchState.PickingTeam)
        {
            _mixScrims.logger?.LogWarning("{Caller}: ignored, match state is {State} (expected PickingTeam).", caller, _mixScrims.MatchState);
            return false;
        }

        if (_mixScrims.activePickingTeam is not { } team)
        {
            _mixScrims.logger?.LogWarning("{Caller}: ignored, no team is currently picking.", caller);
            return false;
        }
        activeTeam = team;

        var captain = activeTeam == Team.CT ? _mixScrims.captainCt : _mixScrims.captainT;
        if (captain == null || _mixScrims.SafeSteamId(captain) != captainSteamId)
        {
            _mixScrims.logger?.LogWarning("{Caller}: ignored, {SteamId} is not the active {Team} picker.", caller, captainSteamId, activeTeam);
            return false;
        }

        expectedCaptain = captain;
        return true;
    }

    /// <summary>Slot read that survives a disposed IPlayer, mirroring SafeSteamId.</summary>
    private static int SafePlayerId(IPlayer? player)
    {
        if (player == null) return -1;
        try { return player.PlayerID; }
        catch { return -1; }
    }

    public void VolunteerAsCaptain(ulong steamId, Team team)
    {
        var player = ResolveConnectedPlayer(steamId, nameof(VolunteerAsCaptain));
        if (player == null) return;

        // TryVolunteerCaptain owns the full eligibility chain so this driver and the
        // !volunteer_captain chat command can never drift apart.
        _mixScrims.TryVolunteerCaptain(player, team);
    }

    public void ChooseStartingSide(ulong steamId, bool stay)
    {
        var state = _mixScrims.MatchState;
        if (state != MatchState.PickingStartingSide)
        {
            _mixScrims.logger?.LogWarning("ChooseStartingSide: ignored, match state is {State} (expected PickingStartingSide).", state);
            return;
        }

        var player = ResolveConnectedPlayer(steamId, nameof(ChooseStartingSide));
        if (player == null) return;

        // HandleCaptainSideChoice owns eligibility (winning captain, or winning-team
        // membership + vote tallying when DisableCaptains is set) — same entry point
        // !stay / !switch and the built-in menu use.
        _mixScrims.HandleCaptainSideChoice(player, stay ? "Stay" : "Switch");
    }

    private IPlayer? ResolveConnectedPlayer(ulong steamId, string caller)
    {
        if (steamId == 0)
        {
            _mixScrims.logger?.LogWarning("{Caller}: ignored, SteamID is 0.", caller);
            return null;
        }

        var player = _mixScrims.GetPlayerBySteamId(steamId);
        if (player == null || !_mixScrims.IsPlayerValid(player))
        {
            _mixScrims.logger?.LogWarning("{Caller}: ignored, no connected player with SteamID {SteamId}.", caller, steamId);
            return null;
        }
        return player;
    }

    private bool IsPlayerOnTeam(IPlayer player, Team team)
    {
        try { return player.PlayerPawn != null && player.PlayerPawn.TeamNum == (int)team; }
        catch { return false; }
    }

    // =========================================================================
    // Original v1.x surface (preserved verbatim)
    // =========================================================================

    public MatchState GetCurrentMatchState()
    {
        return _mixScrims.MatchState;
    }

    public PluginState GetCurrentPluginState()
    {
        return _mixScrims.PluginState;
    }

    public void SetMatchState(MatchState state)
    {
        var previous = _mixScrims.MatchState;
        _mixScrims.MatchState = state;
        // State transitions are infrequent and high-signal. Enable DetailedLogging to correlate
        // issues like "OT side switch dumps players to spec" with the surrounding state
        // machine activity.
        if (previous != state)
        {
            if (previous == MatchState.PickingStartingSide)
            {
                _mixScrims.EndStartingSideRestartHold();
                _mixScrims.CloseSidePickMenu();
                // StartMatch releases the parked restart deliberately once its cvars have
                // landed; every other exit (reset, surrender, map change, captain disconnect)
                // has to hand it back here or the round stays frozen for an hour.
                if (state != MatchState.Match)
                    _mixScrims.ReleasePendingRoundRestart("LeavePickingStartingSide", 1.0f);
            }

            if (_mixScrims.cfg.DetailedLogging)
            {
                _mixScrims.logger.LogInformation("SetMatchState: {Previous} -> {New} (playing CT:{Ct}/T:{T}, picked CT:{PCt}/T:{PT}, ready:{Ready})",
                    previous, state,
                    _mixScrims.playingCtPlayers.Count, _mixScrims.playingTPlayers.Count,
                    _mixScrims.pickedCtPlayers.Count, _mixScrims.pickedTPlayers.Count,
                    _mixScrims.readyPlayers.Count);
            }
            RaiseMatchStateChanged(previous, state);
        }
    }

    public void SetPluginState(PluginState state)
    {
        var previous = _mixScrims.PluginState;
        _mixScrims.PluginState = state;
        if (previous != state)
        {
            if (_mixScrims.cfg.DetailedLogging)
                _mixScrims.logger.LogInformation("SetPluginState: {Previous} -> {New}", previous, state);
            RaisePluginStateChanged(previous, state);
        }
    }

    public void SetCounterTerroristsTeamName(string name)
    {
        _mixScrims.SetTeamName(Team.CT,  name);
    }

    public void SetTerroristsTeamName(string name)
    {
        _mixScrims.SetTeamName(Team.T, name);
    }

    public void StartWarmup()
    {
        _mixScrims.StartWarmup();
    }

    public void StartMapVoting()
    {
        _mixScrims.StartMapVotingPhase();
    }

    public bool StartDeferredMapVote(int voteSeconds)
    {
        return _mixScrims.StartDeferredMapVotePhase(voteSeconds);
    }

    public bool EndDeferredMapVote()
    {
        return _mixScrims.EndDeferredMapVoteNow();
    }

    public bool IsDeferredMapVoteRunning() => _mixScrims.deferredMapVoteActive;

    public void StartTeamPicking()
    {
        _mixScrims.StartTeamPickingPhase();
    }

    public void StartTimeoutCt()
    {
        _mixScrims.StartTimeout(Team.CT);
    }

    public void StartTimeoutT()
    {
        _mixScrims.StartTimeout(Team.T);
    }

    public void StopTimeout()
    {
        _mixScrims.EndTimeout();
    }

    public void SurrenderCt()
    {
        _mixScrims.Surrender(Team.CT);
    }

    public void SurrenderT()
    {
        _mixScrims.Surrender(Team.T);
    }

    public void StartMatch()
    {
        _mixScrims.StartMatch();
    }

    public void StartKnifeRound()
    {
        _mixScrims.StartKnifeRound();
    }

    public void CancelMatch()
    {
        _mixScrims.ResetPluginState();
    }

    public void ChangeMap(string mapName = "", string workshopId = "")
    {
        if (string.IsNullOrEmpty(mapName) && string.IsNullOrEmpty(workshopId))
        {
            _mixScrims.logger.LogError("ChangeMap: Both mapName and workshopId cannot be empty. Please provide at least one.");
            return;
        }

        // Debounce: refuse external map-change requests while another transition is already
        // in flight. Stacking host_workshop_map / map commands across plugins is a known
        // CS2 server crash trigger during the map-transition window.
        var currentState = _mixScrims.mixScrimsService.GetCurrentMatchState();
        if (currentState == MatchState.MapLoading || currentState == MatchState.MapChosen)
        {
            _mixScrims.logger.LogWarning("ChangeMap: ignoring external request to {Map}/{Workshop} - map change already in progress (state={State}).", mapName, workshopId, currentState);
            return;
        }

        if (!string.IsNullOrEmpty(workshopId))
        {
            var map = _mixScrims.GetMapByWorkshopId(workshopId);
            if (map == null)
            {
                _mixScrims.logger.LogError("ChangeMap: Map with workshop ID {WorkshopId} was not found in the config.", workshopId);
                return;
            }
            _mixScrims.LoadSelectedMap(map);
            return;
        }

        var mapByName = _mixScrims.GetMapByName(mapName);
        if (mapByName == null)
        {
            _mixScrims.logger.LogError("ChangeMap: Map with name {MapName} was not found in the config.", mapName);
            return;
        }
        _mixScrims.LoadSelectedMap(mapByName);
    }

    public bool ChangeMapAfterMatch(string mapName, int announceSeconds = 5)
    {
        if (string.IsNullOrEmpty(mapName))
        {
            _mixScrims.logger.LogError("ChangeMapAfterMatch: mapName cannot be empty.");
            return false;
        }

        // Same debounce as ChangeMap: stacking map commands across plugins is a known
        // CS2 crash trigger during the transition window.
        var currentState = _mixScrims.mixScrimsService.GetCurrentMatchState();
        if (currentState == MatchState.MapLoading || currentState == MatchState.MapChosen)
        {
            _mixScrims.logger.LogWarning("ChangeMapAfterMatch: ignoring external request to {Map} - map change already in progress (state={State}).", mapName, currentState);
            return false;
        }

        var map = _mixScrims.GetMapByName(mapName) ?? _mixScrims.GetMapByWorkshopId(mapName);
        if (map == null)
        {
            _mixScrims.logger.LogError("ChangeMapAfterMatch: Map {MapName} was not found in the config.", mapName);
            return false;
        }

        _mixScrims.LoadMapAfterMatch(map, announceSeconds);
        return true;
    }

    public void ForceAllPlayersToReady()
    {
        _mixScrims.ForceReadyAllPlayers();
    }

    public void ForceAllPlayersToUnready()
    {
        _mixScrims.ForceUnreadyAllPlayers();
    }

    public List<ulong> GetPickedCtPlayers()
    {
        return SafeSteamIds(_mixScrims.pickedCtPlayers);
    }

    public List<ulong> GetPickedTPlayers()
    {
        return SafeSteamIds(_mixScrims.pickedTPlayers);
    }

    public void AddPlayerToPickedCtPlayers(ulong steamId)
    {
        var player = _mixScrims.GetPlayerBySteamId(steamId);
        if (player == null)
        {
            _mixScrims.logger.LogError("AddPlayerToPickedCtPlayers: Player with Steam ID {SteamId} was not found.", steamId);
            return;
        }
        _mixScrims.pickedCtPlayers.Add(player);
    }

    public void AddPlayerToPickedTPlayers(ulong steamId)
    {
        var player = _mixScrims.GetPlayerBySteamId(steamId);
        if (player == null)
        {
            _mixScrims.logger.LogError("AddPlayerToPickedTPlayers: Player with Steam ID {SteamId} was not found.", steamId);
            return;
        }
        _mixScrims.pickedTPlayers.Add(player);
    }

    public void RemovePlayerFromPickedCtPlayers(ulong steamId)
    {
        // SafeSteamId on roster entries so a disposed IPlayer ref can't throw from the
        // RemoveAll predicate (same crash class fixed in Events.cs / ForceReady.cs).
        _mixScrims.pickedCtPlayers.RemoveAll(p => _mixScrims.SafeSteamId(p) == steamId);
    }

    public void RemovePlayerFromPickedTPlayers(ulong steamId)
    {
        _mixScrims.pickedTPlayers.RemoveAll(p => _mixScrims.SafeSteamId(p) == steamId);
    }

    public List<ulong> GetPlayingCtPlayers()
    {
        return SafeSteamIds(_mixScrims.playingCtPlayers);
    }

    public List<ulong> GetPlayingTPlayers()
    {
        return SafeSteamIds(_mixScrims.playingTPlayers);
    }

    public IReadOnlyList<int> GetPlayingCtPlayerSlots()
    {
        return SafePlayerIds(_mixScrims.playingCtPlayers);
    }

    public IReadOnlyList<int> GetPlayingTPlayerSlots()
    {
        return SafePlayerIds(_mixScrims.playingTPlayers);
    }

    /// <summary>Snapshot of a roster's live slots, skipping disposed entries but keeping bots.</summary>
    private static List<int> SafePlayerIds(List<IPlayer> roster)
    {
        var result = new List<int>(roster.Count);
        for (var i = 0; i < roster.Count; i++)
        {
            IPlayer entry;
            try { entry = roster[i]; }
            catch (ArgumentOutOfRangeException) { break; }
            var slot = SafePlayerId(entry);
            if (slot >= 0) result.Add(slot);
        }
        return result;
    }

    /// <summary>Snapshot of a roster's live SteamIDs, skipping disposed entries and bots.</summary>
    private List<ulong> SafeSteamIds(List<IPlayer> roster)
    {
        var result = new List<ulong>(roster.Count);
        for (var i = 0; i < roster.Count; i++)
        {
            IPlayer entry;
            try { entry = roster[i]; }
            catch (ArgumentOutOfRangeException) { break; }
            var sid = _mixScrims.SafeSteamId(entry);
            if (sid != 0) result.Add(sid);
        }
        return result;
    }

    public void AddPlayerToPlayingCtPlayers(ulong steamId)
    {
        var player = _mixScrims.GetPlayerBySteamId(steamId);
        if (player == null)
        {
            _mixScrims.logger.LogError("AddPlayerToPlayingCtPlayers: Player with Steam ID {SteamId} was not found.", steamId);
            return;
        }
        _mixScrims.playingCtPlayers.Add(player);
    }

    public void AddPlayerToPlayingTPlayers(ulong steamId)
    {
        var player = _mixScrims.GetPlayerBySteamId(steamId);
        if (player == null)
        {
            _mixScrims.logger.LogError("AddPlayerToPlayingTPlayers: Player with Steam ID {SteamId} was not found.", steamId);
            return;
        }
        _mixScrims.playingTPlayers.Add(player);
    }

    public void RemovePlayerFromPlayingCtPlayers(ulong steamId)
    {
        // SafeSteamId on roster entries so a disposed IPlayer ref can't throw from the
        // RemoveAll predicate.
        _mixScrims.playingCtPlayers.RemoveAll(p => _mixScrims.SafeSteamId(p) == steamId);
    }

    public void RemovePlayerFromPlayingTPlayers(ulong steamId)
    {
        _mixScrims.playingTPlayers.RemoveAll(p => _mixScrims.SafeSteamId(p) == steamId);
    }

    public List<ulong> GetPlayersWaitingForPunishment(ulong steamId)
    {
        return _mixScrims.playersWaitingForPunishment.ToList();
    }

    public void RemovePlayerFromWaitingForPunishmentList(ulong steamId)
    {
        if (!_mixScrims.playersWaitingForPunishment.Contains(steamId))
        {
            _mixScrims.logger.LogWarning("RemovePlayerFromWaitingForPunishmentsList: Player with Steam ID {SteamId} is not in the waiting-for-punishment list.", steamId);
            return;
        }
        _mixScrims.playersWaitingForPunishment.Remove(steamId);
    }

    public void AddPlayerToWaitingForPunishmentList(ulong steamId)
    {
        if (_mixScrims.playersWaitingForPunishment.Contains(steamId))
        {
            _mixScrims.logger.LogWarning("AddPlayerToWaitingForPunishmentsList: Player with Steam ID {SteamId} is already in the waiting-for-punishment list.", steamId);
            return;
        }
        _mixScrims.QueuePlayerPunishment(steamId);
    }

    public void SetCtCaptain(ulong steamId)
    {
        var player = _mixScrims.GetPlayerBySteamId(steamId);
        if (player == null)
        {
            _mixScrims.logger.LogError("SetCtCaptain: Player with Steam ID {SteamId} was not found.", steamId);
            return;
        }
        _mixScrims.PickCtCaptain(player);
    }

    public void SetTCaptain(ulong steamId)
    {
        var player = _mixScrims.GetPlayerBySteamId(steamId);
        if (player == null)
        {
            _mixScrims.logger.LogError("SetTCaptain: Player with Steam ID {SteamId} was not found.", steamId);
            return;
        }
        _mixScrims.PickTCaptain(player);
    }

    public void SetCtCaptainBySlot(int slot)
    {
        if (!TryResolveCaptainSlot(slot, nameof(SetCtCaptainBySlot), out var player)) return;
        _mixScrims.PickCtCaptain(player);
    }

    public void SetTCaptainBySlot(int slot)
    {
        if (!TryResolveCaptainSlot(slot, nameof(SetTCaptainBySlot), out var player)) return;
        _mixScrims.PickTCaptain(player);
    }

    /// <summary>
    /// Refuses rather than falling through to a random draw the way <c>PickCtCaptain</c> does on
    /// an invalid player, so only the slot the caller named can ever fill.
    /// </summary>
    private bool TryResolveCaptainSlot(int slot, string caller, out IPlayer player)
    {
        player = default!;
        if (slot < 0)
        {
            _mixScrims.logger.LogError("{Caller}: ignored, slot {Slot} is not a player slot.", caller, slot);
            return false;
        }

        IPlayer? resolved;
        try { resolved = MixScrims.Core.PlayerManager.GetPlayer(slot); }
        catch (Exception ex)
        {
            _mixScrims.logger.LogError(ex, "{Caller}: slot {Slot} lookup threw.", caller, slot);
            return false;
        }

        if (resolved == null || !_mixScrims.IsPlayerValid(resolved))
        {
            _mixScrims.logger.LogError("{Caller}: ignored, no valid player in slot {Slot}.", caller, slot);
            return false;
        }

        player = resolved;
        return true;
    }

    public void KickNotPlayingPlayers(string? reason = "")
    {
        KickPlayersOutside(SafeSteamIds(_mixScrims.playingCtPlayers).Concat(SafeSteamIds(_mixScrims.playingTPlayers)).ToHashSet(), reason);
    }

    // The control panel's kick, which spares the admin who pressed it.
    internal void KickNotPlayingPlayers(string? reason, ulong sparedSteamId)
    {
        var keep = SafeSteamIds(_mixScrims.playingCtPlayers).Concat(SafeSteamIds(_mixScrims.playingTPlayers)).ToHashSet();
        keep.Add(sparedSteamId);
        KickPlayersOutside(keep, reason);
    }

    public void KickNotPickedPlayers(string? reason = "")
    {
        KickPlayersOutside(SafeSteamIds(_mixScrims.pickedCtPlayers).Concat(SafeSteamIds(_mixScrims.pickedTPlayers)).ToHashSet(), reason);
    }

    /// <summary>Kicks every connected human whose SteamID is absent from <paramref name="keep"/>.</summary>
    private void KickPlayersOutside(HashSet<ulong> keep, string? reason)
    {
        // Bots are skipped, not kept: they all read SteamID 0, so nothing here can tell them apart.
        foreach (var player in _mixScrims.GetPlayers())
        {
            ulong sid;
            try { sid = player.SteamID; }
            catch { continue; }
            if (sid == 0 || keep.Contains(sid)) continue;
            _mixScrims.KickPlayer(sid, reason);
        }
    }

    public void PreventNewPlayersJoining(bool value = false)
    {
        _mixScrims.preventNotPickedPlayersFromJoiningOngoingMatch = value;
    }

    public bool IsNewPlayerJoiningPrevented() => _mixScrims.preventNotPickedPlayersFromJoiningOngoingMatch;

    public void Dispose()
    {
        // Cleanup resources if needed
        // Currently no unmanaged resources to dispose
    }
}
