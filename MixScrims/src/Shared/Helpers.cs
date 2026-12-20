using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared.Menu;
using SwiftlyS2.Shared.Players;

namespace MixScrims;

public sealed partial class MixScrims
{
    // Cached display names last written via SetTeamName so IMixScrims.GetCt/TTeamName
    // can echo them back to consumers. Null means "engine default" (COUNTER-TERRORISTS / TERRORISTS).
    internal string? ctTeamNameOverride = null;
    internal string? tTeamNameOverride = null;

    /// <summary>
    /// Field-write helper that consolidates every <c>captainCt = ...</c> /
    /// <c>captainT = ...</c> assignment across the plugin so a single place
    /// fires the <see cref="MixScrimsService.CaptainAssigned"/> /
    /// <see cref="MixScrimsService.CaptainRemoved"/> events and their <c>…BySlot</c> twins. When replacing a
    /// live captain: both removals fire FIRST for the outgoing player,
    /// then both assignments for the incoming one. No-op assignments
    /// (same SteamID on the same team; for the slot pair, the same IPlayer) don't refire them.
    /// </summary>
    internal void AssignCaptain(Team team, IPlayer? player)
    {
        var current = team == Team.CT ? captainCt : captainT;
        var newValid = player != null && IsPlayerValid(player);

        // Live read first so a slot reused by a reconnect wins, then the id captured at
        // assignment - the only identity left once the engine stops serving a leaver's SteamID.
        ulong oldId = 0;
        if (current != null)
        {
            var liveId = SafeSteamId(current);
            oldId = liveId != 0 ? liveId : (team == Team.CT ? captainCtSteamId : captainTSteamId);
        }

        // Capture needs only the client; IsPlayerValid also demands a pawn, which a captain
        // drawn between map load and spawn does not have yet.
        ulong newId = player != null && IsPlayerConnected(player) ? SafeSteamId(player) : 0;

        // No-op: same non-zero SteamID reassignment on the same team. Skip event fire so
        // idempotent code paths (EnsureCaptainsAlive → PickRandomCaptain returning the
        // same player) don't spam consumers.
        var sameHuman = oldId != 0 && oldId == newId;

        // The slot pair covers bots, which all read SteamID 0. SwiftlyS2 keeps one IPlayer per
        // connection, so the reference is what tells a re-pick from a new occupant of the slot.
        var sameConnection = ReferenceEquals(current, player);
        var oldSlot = current != null && !sameConnection ? SafePlayerId(current) : -1;
        var newSlot = newValid && !sameConnection ? SafePlayerId(player) : -1;

        // Field write first, then event dispatch — subscribers reading the
        // corresponding snapshot getter (e.g. GetCtCaptain) inside their handler
        // will see the post-assignment state.
        if (team == Team.CT) { captainCt = player; captainCtSteamId = newId; }
        else if (team == Team.T) { captainT = player; captainTSteamId = newId; }

        if (oldId != 0 && !sameHuman)
            mixScrimsService.RaiseCaptainRemoved(team, oldId);
        if (oldSlot >= 0)
            mixScrimsService.RaiseCaptainRemovedBySlot(team, oldSlot);
        if (newValid && newId != 0 && !sameHuman)
            mixScrimsService.RaiseCaptainAssigned(team, newId);
        if (newSlot >= 0)
            mixScrimsService.RaiseCaptainAssignedBySlot(team, newSlot);
    }

    /// <summary>
    /// Retrieves the server prefix to be used for command recognition or display.
    /// </summary>
    internal string GetServerPrefix()
    {
        var serverPrefix = cfg.GlobalServerPrefix;
        if (string.IsNullOrEmpty(serverPrefix))
        {
            serverPrefix = Core.Localizer["server_prefix"];
        }
        return serverPrefix;
    }

    /// <summary>
    /// Prints a message to a specified player.
    /// </summary>
    internal void PrintMessageToPlayer(IPlayer? player, string message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            logger.LogError("PrintMessageToPlayer: message is invalid");
            return;
        }

        Core.Scheduler.NextTick(() =>
        {
            if (player == null || !player.IsValid)
            {
                if (cfg.DetailedLogging)
                    logger.LogDebug("PrintMessageToPlayer: target is not a player entity anymore");
                return;
            }
            player.SendChat(GetServerPrefix() + " " + message);
        });
    }

    /// <summary>
    /// Prints a message to a list of specified players.
    /// </summary>
    internal void PrintMessageToCertainPlayers(List<IPlayer> players, string message)
    {
        if (players == null)
        {
            logger.LogError("PrintMessageToCertainPlayers: players list is invalid");
            return;
        }
        foreach (var player in players)
        {
            PrintMessageToPlayer(player, message);
        }
    }

    /// <summary>
    /// Prints a message to all players in the server.
    /// </summary>
    internal void PrintMessageToAllPlayers(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            logger.LogError("PrintMessageToAllPlayers: message is invalid");
            return;
        }

        Core.Scheduler.NextTick(() =>
        {
            Core.PlayerManager.SendChat(GetServerPrefix() + " " + message);
        });
    }

    /// <summary>
    /// Sends a message to all players in the specified team.
    /// </summary>
    internal void PrintMessageToTeam(Team team, string message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            logger.LogError("PrintMessageToTeam: message is invalid");
            return;
        }

        var playersInTeam = GetPlayersInTeam(team);
        PrintMessageToCertainPlayers(playersInTeam, message);
    }

    /// <summary>
    /// Checks if the player is valid (not null, has a controller, and is on a valid team).
    /// Safe against stale/disposed IPlayer references whose property access throws.
    /// </summary>
    internal bool IsPlayerValid(IPlayer? player)
    {
        if (player == null) return false;
        try { return player.IsValid; }
        catch (ObjectDisposedException) { return false; }
        catch (Exception) { return false; }
    }

    /// <summary>
    /// Controller validity without <see cref="IPlayer.IsValid"/>'s pawn demand, so callers reach
    /// players who are connected but not spawned - the team-select screen most of all.
    /// </summary>
    internal bool IsPlayerConnected(IPlayer? player)
    {
        if (player == null) return false;
        try { return player.Controller is { IsValid: true, IsHLTV: false }; }
        catch (ObjectDisposedException) { return false; }
        catch (Exception) { return false; }
    }

    /// <summary>
    /// Validates the current captain references and clears any that are null, disposed, or otherwise
    /// invalid. If a captain reference is cleared and the corresponding team has playing/picked players
    /// available, attempts to re-pick a replacement captain from those rosters.
    /// </summary>
    internal void EnsureCaptainsAlive()
    {
        if (captainCt != null && !IsPlayerValid(captainCt))
        {
            logger.LogWarning("EnsureCaptainsAlive: CT captain reference is invalid/disposed, clearing.");
            AssignCaptain(Team.CT, null);
        }

        if (captainT != null && !IsPlayerValid(captainT))
        {
            logger.LogWarning("EnsureCaptainsAlive: T captain reference is invalid/disposed, clearing.");
            AssignCaptain(Team.T, null);
        }

        if (captainCt == null)
        {
            // PickRandomCaptain is consulted before the bot fallbacks: a human sitting in
            // Spectator is in neither roster list, and seating a bot here would let the
            // pick ladder auto-resolve without prompting them.
            IPlayer? replacement =
                playingCtPlayers.FirstOrDefault(p => IsPlayerValid(p) && !IsBot(p))
                ?? pickedCtPlayers.FirstOrDefault(p => IsPlayerValid(p) && !IsBot(p))
                ?? PickRandomCaptain(Team.CT)
                ?? playingCtPlayers.FirstOrDefault(IsPlayerValid)
                ?? pickedCtPlayers.FirstOrDefault(IsPlayerValid);
            if (replacement != null)
            {
                AssignCaptain(Team.CT, replacement);
                SetCaptainClanTag(replacement, Team.CT);
                if (cfg.DetailedLogging)
                    logger.LogInformation("EnsureCaptainsAlive: Re-picked CT captain: {Name}", replacement.Name);
            }
        }

        if (captainT == null)
        {
            IPlayer? replacement =
                playingTPlayers.FirstOrDefault(p => IsPlayerValid(p) && !IsBot(p))
                ?? pickedTPlayers.FirstOrDefault(p => IsPlayerValid(p) && !IsBot(p))
                ?? PickRandomCaptain(Team.T)
                ?? playingTPlayers.FirstOrDefault(IsPlayerValid)
                ?? pickedTPlayers.FirstOrDefault(IsPlayerValid);
            if (replacement != null)
            {
                AssignCaptain(Team.T, replacement);
                SetCaptainClanTag(replacement, Team.T);
                if (cfg.DetailedLogging)
                    logger.LogInformation("EnsureCaptainsAlive: Re-picked T captain: {Name}", replacement.Name);
            }
        }
    }

    /// <summary>
    /// Determines whether the specified player is a bot.
    /// </summary>
    internal bool IsBot(IPlayer? player)
    {
        return player != null && player.IsFakeClient;
    }

    /// <summary>
    /// YES votes needed to carry a vote: ceil(count * ratio), floored by <paramref name="minimumVotes"/>.
    /// Shared by RTV and the server-wide vote kick so the two cannot drift apart.
    /// </summary>
    internal static int ComputeVoteThreshold(int count, int minimumVotes, double ratio)
    {
        if (count <= 0)
            return Math.Max(1, minimumVotes);
        var byRatio = (int)Math.Ceiling(count * ratio);
        return Math.Max(minimumVotes, byRatio);
    }

    /// <summary>
    /// Returns a list of all valid players.
    /// </summary>
    internal List<IPlayer> GetPlayers()
    {
        return Core.PlayerManager.GetAllValidPlayers().ToList();
    }

    /// <summary>
    /// Returns a list of players currently playing (CT or T).
    /// Team membership is read from the CONTROLLER, not the pawn: a player who self-specs while
    /// alive (<c>jointeam 1</c>) gets their controller moved to Spectator immediately, but their
    /// pawn keeps the old TeamNum until it is destroyed - observed to outlive several rounds.
    /// Reading the pawn makes the vacated slot look occupied, which blocks a replacement from
    /// joining until the departing player disconnects.
    /// </summary>
    internal List<IPlayer> GetPlayingPlayers()
    {
        return GetPlayers()
            .Where(p => IsPlayerValid(p)
                && p.PlayerPawn != null
                && (p.Controller?.TeamNum == 2
                || p.Controller?.TeamNum == 3))
                .ToList()!;
    }

    /// <summary>
    /// Returns a list of players for a specified team.
    /// </summary>
    internal List<IPlayer> GetPlayersInTeam(Team team)
    {
        var teamNum = (int)team;
        var players = GetPlayingPlayers();
        var result = new List<IPlayer>();
        foreach (var player in players)
        {
            if (player.Controller?.TeamNum == teamNum)
                result.Add(player);
        }
        return result;
    }

    /// <summary>
    /// Returns a list of players who haven't readied up yet. In TestMode bots are treated as
    /// implicitly ready and excluded from this list, so the "not ready: ..." announcement and
    /// the center-HTML display don't drown in bot names during scrim/staging sessions.
    /// </summary>
    internal List<IPlayer> GetNotReadyPlayers()
    {
        // Not GetPlayers(): that demands a pawn, hiding everyone on the team-select screen. Chat
        // and center-HTML re-filter on IsPlayerValid, so this widens only the scoreboard path.
        var allPlayers = Core.PlayerManager.GetAllPlayers().Where(IsPlayerConnected).ToList();
        if (allPlayers.Count == 0)
            return new List<IPlayer>();

        return allPlayers
            .Where(player => !(cfg.TestMode && IsBot(player)))
            .Where(player =>
            {
                var playerId = player.SteamID;
                return !readyPlayers.Any(e => e.SteamId == playerId);
            })
            .ToList();
    }

    /// <summary>
    /// Effective ready count used for state-transition decisions and UI counters. In TestMode
    /// every connected bot is counted as implicitly ready on top of the human ready list, so
    /// a lone human running !forceready in a bot-filled staging lobby can finalize the match.
    /// Bots are never inserted into <see cref="readyPlayers"/> itself because they all share
    /// SteamID 0, which would collapse them onto a single dedup slot. Recomputed from live
    /// presence, so an unpurged roster entry cannot inflate the phase-advance threshold.
    /// </summary>
    internal int GetEffectiveReadyCount()
    {
        int humanCount = readyPlayers.Count(e => IsPlayerConnected(e.Player));

        if (!cfg.TestMode)
            return humanCount;

        int botCount = GetPlayers().Count(IsBot);
        return humanCount + botCount;
    }

    /// <summary>
    /// Returns a list of maps that can be voted for. <paramref name="excludeRunningMap"/> is for
    /// RTV, which re-rolls from Warmup before <c>StartMatch</c> has recorded the current map in
    /// <c>playedMaps</c> and would otherwise offer the map we are standing on. Every other vote
    /// leaves the running map to the <c>DisallowVotePreviousMaps</c> history alone.
    /// </summary>
    internal List<MapDetails> GetMapsToVote(bool excludeRunningMap = false)
    {
        var pool = mapsConfig.Maps
            .Where(m => !playedMaps.Any(pm =>
                string.Equals(pm.CanonicalId, m.CanonicalId, StringComparison.OrdinalIgnoreCase))).ToList();

        if (!excludeRunningMap) return pool;

        var running = GetRunningMap();
        if (running is null) return pool;

        var others = pool
            .Where(m => !string.Equals(m.CanonicalId, running.CanonicalId, StringComparison.OrdinalIgnoreCase))
            .ToList();

        // A one-map pool has nothing else to offer, and an empty vote sends MapVoting to Reset.
        return others.Count > 0 ? others : pool;
    }

    /// <summary>The running map's configured entry, or null when <c>maps.jsonc</c> does not list it.</summary>
    internal MapDetails? GetRunningMap()
    {
        if (Core.Engine is not { } engine) return null;

        // The engine names a workshop map by an internal name no entry carries; "0"/blank means stock.
        var workshopId = engine.WorkshopId?.Trim() ?? string.Empty;
        if (workshopId.Length > 0 && workshopId != "0" && GetMapByWorkshopId(workshopId) is { } workshopMap)
            return workshopMap;

        var mapName = engine.GlobalVars.MapName.ToString();
        return string.IsNullOrEmpty(mapName) ? null : GetMapByName(mapName);
    }

    /// <summary>
    /// Determines the number of players required to start the game.
    /// </summary>
    internal int GetNumberOfPlayersRequiredToStart()
    {
        int totalPlayers = GetPlayers().Count;
        if (cfg.RequireAllConnectedPlayersToBeReady)
        {
            if (totalPlayers < cfg.MinimumReadyPlayers)
                return cfg.MinimumReadyPlayers;
            return totalPlayers;
        }

        return cfg.MinimumReadyPlayers;
    }

    /// <summary>
    /// Returns a player by their name.
    /// </summary>
    internal IPlayer? GetPlayerByName(string playerName)
    {
        return GetPlayers().FirstOrDefault(p =>
            string.Equals(p.Name, playerName, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Resolves a chat-typed target through SwiftlyS2's own matcher, so partial names, #userid,
    /// SteamID64 and @-groups all behave as they do in every other plugin on the server.
    /// Ambiguous input resolves to nothing - a kick must never guess between two matches.
    /// </summary>
    internal IPlayer? FindTargetByQuery(IPlayer caller, string query, out bool ambiguous)
    {
        // IncludeSelf keeps the caller in range so self-targeting keeps its own
        // message instead of degrading into "not found".
        var matches = Core.PlayerManager
            .FindTargettedPlayers(caller, query, TargetSearchMode.IncludeSelf)
            .Where(IsPlayerValid)
            .ToList();

        ambiguous = matches.Count > 1;
        return ambiguous ? null : matches.FirstOrDefault();
    }

    internal IPlayer? GetPlayerBySteamId(ulong steamId)
    {
        return GetPlayers().FirstOrDefault(p => p.SteamID == steamId);
	}

    /// <summary>
    /// Pauses the match using cvar.
    /// </summary>
    internal void PauseMatch()
    {
        if (cfg.DetailedLogging)
            logger.LogInformation("Pausing match");
        Core.Scheduler.NextTick(() =>
        {
            if (Core.Engine is { } engine)
                engine.ExecuteCommand("mp_pause_match");
            else
                logger.LogWarning("PauseMatch: Core.Engine unavailable; skipping mp_pause_match.");
        });
    }

    /// <summary>
    /// Unpauses the match using cvar.
    /// </summary>
    internal void UnpauseMatch()
    {
        if (cfg.DetailedLogging)
            logger.LogInformation("Unpausing match");
        Core.Scheduler.NextTick(() =>
        {
            if (Core.Engine is { } engine)
                engine.ExecuteCommand("mp_unpause_match");
            else
                logger.LogWarning("UnpauseMatch: Core.Engine unavailable; skipping mp_unpause_match.");
        });
    }

    /// <summary>
    /// Retrieves the details of a map by its display name or its identifier.
    /// </summary>
    internal MapDetails? GetMapByName(string mapName)
    {
        // CanonicalId as well as Id, so a bare `3070596702` still finds a `ws:`-prefixed entry.
        return mapsConfig.Maps.FirstOrDefault(m =>
            string.Equals(m.Name, mapName, StringComparison.OrdinalIgnoreCase)
            || string.Equals(m.Id, mapName, StringComparison.OrdinalIgnoreCase)
            || string.Equals(m.CanonicalId, mapName, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Retrieves the map details associated with the specified workshop identifier.
    /// </summary>
	internal MapDetails? GetMapByWorkshopId(string workshopId)
	{
		// Compare resolved ids so a `ws:`-prefixed entry and a bare numeric argument match.
		var wanted = MapDetails.ResolveWorkshopId(workshopId);
		if (wanted == null)
			return null;

		return mapsConfig.Maps.FirstOrDefault(m =>
			string.Equals(m.ResolvedWorkshopId, wanted, StringComparison.OrdinalIgnoreCase));
	}

	/// <summary>
	/// Respawns the specified player if they are eligible for respawn.
	/// </summary>
	internal void RespawnPlayer(IPlayer player)
    {
        if (!canPlayerBeRespawned)
        {
            if (cfg.DetailedLogging)
                logger.LogInformation("RespawnPlayer: Player respawning is currently disabled.");
            return;
        }

        if (cfg.DetailedLogging)
            logger.LogInformation("Respawning player {PlayerName}", player.Name);

        try
        {
            if (IsPlayerValid(player))
            {
                player.Controller.RespawnAsync();
            }
            else
            {
                logger.LogWarning("RespawnPlayer: Player {PlayerName} is no longer valid, skipping respawn.", player.Name ?? "Unknown");
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "RespawnPlayer: Error while respawning player {PlayerName}", player.Name ?? "Unknown");
        }

    }

    /// <summary>
    /// Closes the player's open menu if it is one of this plugin's.
    /// </summary>
    internal void CloseMenuForPlayer(IPlayer player)
    {
        if (!IsBot(player) && IsPlayerValid(player))
        {
            Core.Menu.CloseFor(player);
        }
    }

    /// <summary>
    /// Builds a phase's menu, or logs and returns null: SwiftlyS2's <c>Build()</c> throws when menus.jsonc routes
    /// <paramref name="menuId"/> to a renderer nobody registered, and the caller must still arm its timers.
    /// </summary>
    internal IMenu? TryBuildMenu(IMenuBuilder builder, string menuId)
    {
        try
        {
            return builder.Build();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Menu {MenuId} could not be built; the phase carries on without it.", menuId);
            return null;
        }
    }

    /// <summary>Opens a phase's menu, logging instead of throwing, so one failed open cannot skip the caller's timers.</summary>
    internal void TryOpenMenu(IMenu? menu, IPlayer player)
    {
        if (menu == null) return;
        try
        {
            menu.Open(player);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Menu {MenuId} could not be opened for slot {Slot}; the phase carries on without it.", menu.Id, SafePlayerId(player));
        }
    }

    /// <summary>
    /// Formats a server ban command by replacing placeholders with the specified Steam ID, duration, and reason.
    /// </summary>
    internal string FormatBanCommand(ulong steamId)
    {
        var command = cfg.PlayerLeavePunishment.ServerCommand;
        command = command.Replace("{steamId}", steamId.ToString());
        command = command.Replace("{duration}", cfg.PlayerLeavePunishment.BanDurationMinutes.ToString());
        command = command.Replace("{reason}", cfg.PlayerLeavePunishment.BanReason);
        return command;
    }

    // Throttles disposed-reference warnings: one warning per unique IPlayer instance (identity
    // hash from RuntimeHelpers.GetHashCode, which is safe on disposed objects because it does
    // not touch the disposed instance's own state). Prevents log floods when a disposed ref
    // stays in a tracked list and is polled on every tick.
    private readonly HashSet<int> _loggedDisposedPlayerHashes = new();

    /// <summary>
    /// Reads <see cref="IPlayer.SteamID"/> from a possibly-null or possibly-disposed reference,
    /// returning <c>0UL</c> on any failure.
    /// </summary>
    /// <remarks>
    /// SwiftlyS2 can dispose a Player between the time it was added to a roster list and the time
    /// it is read, and every direct property access then throws, so roster LINQ must go through
    /// this. Rosters never contain bots, so a returned <c>0UL</c> unambiguously means disposed.
    /// </remarks>
    internal ulong SafeSteamId(IPlayer? player)
    {
        if (player is null) return 0UL;
        try
        {
            return player.SteamID;
        }
        catch (ObjectDisposedException)
        {
            LogDisposedIfNew(player, "SafeSteamId");
            return 0UL;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "SafeSteamId: unexpected error reading SteamID from tracked player reference.");
            return 0UL;
        }
    }

    /// <summary>
    /// Safely reads <see cref="IPlayer.PlayerID"/> from a possibly-null or possibly-disposed
    /// player reference. Returns <c>-1</c> on any failure. Same disposal-safety rationale as
    /// <see cref="SafeSteamId"/>.
    /// </summary>
    internal int SafePlayerId(IPlayer? player)
    {
        if (player is null) return -1;
        try
        {
            return player.PlayerID;
        }
        catch (ObjectDisposedException)
        {
            LogDisposedIfNew(player, "SafePlayerId");
            return -1;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "SafePlayerId: unexpected error reading PlayerID from tracked player reference.");
            return -1;
        }
    }

    /// <summary>
    /// True when two possibly-disposed references point at the same player. SteamID is the
    /// primary key; it reads 0 for a disposed reference and for a live bot alike, so the
    /// player id is the fallback.
    /// </summary>
    internal bool IsSamePlayer(IPlayer? a, IPlayer? b)
    {
        if (a is null || b is null) return false;
        if (ReferenceEquals(a, b)) return true;

        var steamA = SafeSteamId(a);
        var steamB = SafeSteamId(b);
        if (steamA != 0 && steamB != 0) return steamA == steamB;

        var idA = SafePlayerId(a);
        return idA >= 0 && idA == SafePlayerId(b);
    }

    /// <summary>
    /// Reads a player's name from a possibly-null or possibly-disposed reference, falling back to
    /// <c>Slot {id}</c> or a sentinel (<c>&lt;null&gt;</c>, <c>&lt;disposed&gt;</c>, <c>&lt;error&gt;</c>).
    /// </summary>
    /// <remarks>
    /// <b>Call only below an <see cref="IsPlayerValid"/> guard, and only on the game thread.</b>
    /// <c>IPlayer.Name</c> derefs a ServerSideClient pointer unguarded, so a torn-down client
    /// SIGSEGVs the host - the catch below cannot contain that.
    /// </remarks>
    internal string SafePlayerName(IPlayer? player)
    {
        if (player is null) return "<null>";
        try
        {
            var name = player.Name;
            return string.IsNullOrEmpty(name) ? $"Slot {SafePlayerId(player)}" : name;
        }
        catch (ObjectDisposedException)
        {
            LogDisposedIfNew(player, "SafePlayerName");
            return "<disposed>";
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "SafePlayerName: unexpected error reading PlayerName from tracked player reference.");
            return "<error>";
        }
    }

    private void LogDisposedIfNew(IPlayer player, string context)
    {
        var identity = RuntimeHelpers.GetHashCode(player);
        if (_loggedDisposedPlayerHashes.Add(identity))
        {
            logger.LogWarning("{Context}: encountered disposed IPlayer reference (identity=0x{Identity:X}) in a tracked collection; skipping this entry. Subsequent hits on the same reference are suppressed. See HandleDisconnectedPlayer roster cleanup for the release path.",
                context, identity);
        }
    }
}
