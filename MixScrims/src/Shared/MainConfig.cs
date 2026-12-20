using System.Text.Json.Serialization;
using MixScrims.Contract;

namespace MixScrims;

public class MainConfig
{
    // Debug settings
    public bool TestMode { get; set; } = false;
    public bool DetailedLogging { get; set; } = false;
    // Match settings
    public string GlobalServerPrefix { get; set; } = "[ [darkred]MixScrims [default]]";
    public int MinimumReadyPlayers { get; set; } = 10;
    public bool RequireAllConnectedPlayersToBeReady { get; set; } = true;
    public bool AdminCommandsBypassPlayerLimit { get; set; } = false;
    public bool FaceitLikeDamageControl { get; set; } = true;
    public bool MoveOverflowPlayersToSpec { get; set; } = true;
    public int DisallowVotePreviousMaps { get; set; } = 2;
    public int DefaultVoteTimeSeconds { get; set; } = 30;
    // Seconds a captain has to pick before one is chosen for them; 0 disables the backstop.
    public int PickTimeoutSeconds { get; set; } = 90;
    public int TimeoutDurationSeconds { get; set; } = 60;
    public int Timeouts { get; set; } = 3;

    // Built-in presentation suppression (v2.0.0+). When true, MixScrims skips
    // its own in-game UI so a consumer plugin can render the same information
    // through a richer surface (CustomHUD, external dashboard, etc.). Runtime
    // overrides are available via IMixScrims.SetBuiltInMenusSuppressed and
    // SetBuiltInCenterHtmlSuppressed.
    public bool SuppressBuiltInMenus { get; set; } = false;
    public bool SuppressBuiltInCenterHtml { get; set; } = false;

    // Niche settings
    public bool PreventNotPickedPlayersFromJoiningOngoingMatch { get; set; } = false;
    public bool KickPlayersNotInMatch { get; set; } = false;
    public bool SkipTeamPicking { get; set; } = false;
    // Also forfeits the whole-team starting-side vote: sides stay as team picking assigned them.
    public bool SkipKnifeRoundWhenPickingAndCaptainsDisabled { get; set; } = false;
    public bool AllowVolunteerCaptains { get; set; } = false;
    public bool SkipMapVoting { get; set; } = false;
    public bool DisableCaptains { get; set; } = false;
    // Captain leaving mid-pick: true resets the mix, false draws a replacement and carries on.
    public bool ResetOnCaptainLeave { get; set; } = true;
    public bool ShowReadyStatusInChat { get; set; } = true;
    public bool ShowReadyStatusInScoreboard { get; set; } = false;
    public bool ShowReadyStatusInCenterHtml { get; set; } = true;
    public bool HideReadyStatusInCenterWhenReady { get; set; } = false;
    public bool MovePlayersToSpecDuringTeamPicking { get; set; } = true;

    // Announcement timers
    public AnnouncementTimers ChatAnnouncementTimers { get; set; } = new();
    public List<string> CommandRemindersLocalization { get; set; } =
    [
        "timeout",
        "ready",
        "invite",
        "rtv"
    ];

    // Per-reminder suppression: phase names (MatchState enum names, case-insensitive) in which
    // the reminder should NOT be broadcast. Reminders absent from this dict are always shown.
    // Unknown phase names are ignored (no error), so it's safe to hand-edit config.jsonc.
    public Dictionary<string, List<string>> HideCommandRemindersDuringPhases { get; set; } = new()
    {
        { "ready", new() { "PickingTeam", "KnifeRound", "Match", "Timeout" } },
        { "rtv",   new() { "PickingTeam", "KnifeRound", "Match", "Timeout" } }
    };

    // Vote kick settings
    public VoteKickConfig VoteKick { get; set; } = new();

    // Rock the vote settings
    public RtvConfig Rtv { get; set; } = new();

    // Surrender vote settings
    public SurrenderConfig Surrender { get; set; } = new();

    // Timeout vote settings. The timeout itself is tuned by TimeoutDurationSeconds / Timeouts.
    public TimeoutVoteConfig TimeoutVote { get; set; } = new();

    // Auto reset when players leave during match
    public AutoResetOnLeaveConfig AutoResetOnLeave { get; set; } = new();

    // Player leave punishment settings
    public bool PunishPlayerLeaves { get; set; } = false;
    public LeavePunishment PlayerLeavePunishment { get; set; } = new();

    // Commands
    public Dictionary<string, CommandInfo> Commands { get; set; } = new()
    {
        // Admin commands
        { "mix", new() { Permission = "managemix", Aliases = [] } },
        { "mix_reset", new() { Permission = "managemix", Aliases = ["reset"] } },
        { "mix_start", new() { Permission = "managemix", Aliases = ["start"] } },
        { "forceready", new() { Permission = "managemix", Aliases = ["fr"] } },
        { "forceunready", new() { Permission = "managemix", Aliases = ["fur"] } },
        { "captain", new() { Permission = "managemix", Aliases = ["cap", "capt"] } },
        { "map", new() { Permission = "managemix", Aliases = ["changemap"] } },
        { "maps", new() { Permission = "managemix", Aliases = ["maplist"] } },
        { "maplist_all", new() { Permission = "managemix", Aliases = ["allmaps", "maps_all"] } },

        // Player commands
        { "ready", new() { Permission = "", Aliases = ["r"] } },
        { "unready", new() { Permission = "", Aliases = ["u", "ur"] } },
        { "revote", new() { Permission = "", Aliases = ["rv"] } },
        { "rtv", new() { Permission = "", Aliases = ["rockthevote"] } },
        { "timeout", new() { Permission = "", Aliases = ["pause"] } },
        { "surrender", new() { Permission = "", Aliases = ["gg"] }  },
        { "invite", new() { Permission = "", Aliases = ["inv"] } },
        { "stay", new() { Permission = "", Aliases = ["st"] } },
        { "switch", new() { Permission = "", Aliases = ["swap"] } },
        { "volunteer_captain", new() { Permission = "", Aliases = ["volcap", "selfcapt"] }   },
        { "votekick", new() { Permission = "", Aliases = ["vk"] } },
    };

}

public class MapDetails
{
    public string Name { get; set; } = string.Empty;

    /// <summary>Official map name, a workshop id, or null to use <see cref="Name"/> as the identifier.</summary>
    public string? Id { get; set; }

    /// <summary>Accepts <c>ws:3070596702</c> or <c>3070596702</c>; null when the value names no workshop item.</summary>
    public static string? ResolveWorkshopId(string? value)
    {
        var id = value?.Trim() ?? string.Empty;
        if (id.StartsWith("ws:", StringComparison.OrdinalIgnoreCase))
            id = id[3..].Trim();
        else if (!long.TryParse(id, out _))
            return null;

        return id.Length > 0 ? id : null;
    }

    [JsonIgnore]
    public string? ResolvedWorkshopId => ResolveWorkshopId(Id);

    [JsonIgnore]
    public bool IsWorkshop => ResolvedWorkshopId is not null;

    /// <summary>
    /// What every map-change command must be given — never <see cref="Name"/> when an
    /// <see cref="Id"/> exists, because the engine prefix-matches a loose name against
    /// installed maps and can resolve it to a different map.
    /// </summary>
    [JsonIgnore]
    public string CanonicalId
    {
        get
        {
            if (ResolvedWorkshopId is { } workshop) return workshop;
            var id = Id?.Trim() ?? string.Empty;
            return id.Length > 0 ? id : Name.Trim();
        }
    }

    /// <summary>The map's name in menus, votes and chat: <see cref="Name"/>, or <see cref="CanonicalId"/> for an entry carrying only an Id.</summary>
    [JsonIgnore]
    public string Label => string.IsNullOrWhiteSpace(Name) ? CanonicalId : Name;

    /// <summary>This entry as <c>IMixScrims.GetConfiguredMapPool</c> and the map menus' row tags carry it.</summary>
    /// <returns>Null for an entry carrying no identifier, which <c>ChangeMap</c> could never resolve.</returns>
    internal MapPoolEntry? ToPoolEntry()
    {
        // The resolved id, so a consumer never has to strip a `ws:` prefix itself.
        var id = CanonicalId;
        if (id.Length == 0) return null;
        // Label, which every map vote member keys on, so a row's tag names its map as the vote does.
        return new MapPoolEntry(Label, id);
    }
}

public class VotedMap
{
    public MapDetails Map { get; set; } = new();
    public List<int> VotedBy { get; set; } = [];
    public int Votes { get; set; } = 0;
}
public class AnnouncementTimers
{
    public int PlayersReadyStatus { get; set; } = 30;
    public int CaptainsAnnouncements { get; set; } = 30;
    public int CommandReminders { get; set; } = 320;
}

public class LeavePunishment
{
    public string ServerCommand { get; set; } = "sw_ban {steamId} {duration} {reason}";
    public int BanDurationMinutes { get; set; } = 15;
    public string BanReason { get; set; } = "Leaving during a MixScrims match";
    public int Sensitivity { get; set; } = 2;
    public int WaitBeforePunishmentSeconds { get; set; } = 300;
}

public class CommandInfo
{
    public string Permission { get; set; } = string.Empty;
    public List<string> Aliases { get; set; } = [];
}

public class VoteKickConfig
{
    public bool Enabled { get; set; } = true;
    public int VoteKickTime { get; set; } = 30;

    // Both read only while a consumer has switched vote kick server-wide; a team vote is
    // unanimous and has no threshold to tune. Defaults mirror Rtv so the two bars match
    // out of the box, but they are separate knobs - retuning RTV must not move this one.
    public int MinimumVotesRequired { get; set; } = 1;
    public double VoteThresholdRatio { get; set; } = 0.5;
}

public class RtvConfig
{
    public bool Enabled { get; set; } = false;
    public int MinimumPlayersRequired { get; set; } = 1;
    public int MinimumVotesRequired { get; set; } = 1;
    public double VoteThresholdRatio { get; set; } = 0.5;
}

/// <summary>Surrender vote (<c>!surrender</c> / <c>!gg</c>).</summary>
public class SurrenderConfig
{
    public bool Enabled { get; set; } = true;

    /// <summary>0 falls back to <c>DefaultVoteTimeSeconds</c>.</summary>
    public int VoteTimeSeconds { get; set; } = 0;

    public int MinimumVotesRequired { get; set; } = 1;

    /// <summary>Of the whole team including the caller, whose implicit yes is already counted.</summary>
    public double VoteThresholdRatio { get; set; } = 1.0;

    /// <summary>Pass without a ballot at or below this size; 0 always opens one.</summary>
    public int AutoPassTeamSize { get; set; } = 2;
}

/// <summary>Timeout vote (<c>!timeout</c> / <c>!pause</c>); the timeout itself is <c>TimeoutDurationSeconds</c> / <c>Timeouts</c>.</summary>
public class TimeoutVoteConfig
{
    public bool Enabled { get; set; } = true;

    /// <summary>0 falls back to <c>DefaultVoteTimeSeconds</c>.</summary>
    public int VoteTimeSeconds { get; set; } = 0;

    public int MinimumVotesRequired { get; set; } = 1;

    /// <summary>Of the whole team; 0.8 is "everyone but one" on the 5-man teams this plugin targets.</summary>
    public double VoteThresholdRatio { get; set; } = 0.8;

    /// <summary>Pass without a ballot at or below this size; 0 always opens one.</summary>
    public int AutoPassTeamSize { get; set; } = 2;
}

public class AutoResetOnLeaveConfig
{
    public bool Enabled { get; set; } = false;
    public int MinimumPlayersRequired { get; set; } = 10;
    public int GracePeriodSeconds { get; set; } = 30;
}

