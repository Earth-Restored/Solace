using Solace.ApiServer.Types.Tappables;

namespace Solace.ApiServer.Features.Tappables;

internal sealed record TappablesResponse(
    IEnumerable<object> KillSwitchedTileIds,
    IEnumerable<ActiveLocation> ActiveLocations
);
