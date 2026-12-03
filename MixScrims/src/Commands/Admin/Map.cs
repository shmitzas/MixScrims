using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared.Commands;
using SwiftlyS2.Shared.Players;

namespace MixScrims;

public partial class MixScrims
{
    ///<summary>
    ///Changes the map to the specified map (if the map exists in the configuration)
    ///</summary>
    [Command("map", false, "managemix", HelpText = "Changes the current map to the specified map. Usage: !map <mapname>")]
    public void OnGoToMap(ICommandContext context)
    {
        var admin = context.Sender;
        if (context.Args.Length < 1)
        {
            logger.LogError("OnGoToMap: No map name provided");
            if (admin != null)
            {
                PrintMessageToPlayer(admin, Core.Localizer["error.invalid_args", "!map <map_name>, eg Mirage or de_mirage"]);
            }
            return;
        }

        var mapName = context.Args[0];
        if (string.IsNullOrEmpty(mapName))
        {
            logger.LogError("OnGoToMap: No map name provided");
            if (admin != null)
            {
                PrintMessageToPlayer(admin, Core.Localizer["error.invalid_args", "!map <map_name>, eg Mirage or de_mirage"]);
            }
            return;
        }

        var map = GetMapByName(mapName);
        if (map == null)
        {
            logger.LogError("OnGoToMap: Map not found in configuration: {MapName}", mapName);
            if (admin != null)
            {
                PrintMessageToPlayer(admin, Core.Localizer["error.map_not_found", mapName]);
            }
            return;
        }

        ChangeMapByAdmin(admin, map);
    }

    /// <summary><c>!map</c> once the map is resolved, shared with the control panel's change-map page.</summary>
    internal void ChangeMapByAdmin(IPlayer? admin, MapDetails map)
    {
        if (admin == null)
        {
            if (cfg.DetailedLogging)
                logger.LogInformation("Map changed by Console");
            PrintMessageToAllPlayers(Core.Localizer["command.go_to_map", "Console", map.Label]);
        }
        else
        {
            if (cfg.DetailedLogging)
                logger.LogInformation("Map changed by {AdminName}", admin.Name);
            PrintMessageToAllPlayers(Core.Localizer["command.go_to_map", admin.Name, map.Label]);
        }

        LoadSelectedMap(map);
    }
}
