using Solace.ApiServer.Types.Common;

namespace Solace.ApiServer.Features.Buildplates;

internal sealed record EncounterInstanceRequest(
    string TileId,
    Coordinate? Coordinate = null,
    Coordinate? PlayerCoordinate = null
);
