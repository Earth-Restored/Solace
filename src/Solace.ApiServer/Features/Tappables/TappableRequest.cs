using Solace.ApiServer.Types.Common;

namespace Solace.ApiServer.Features.Tappables;

internal sealed record TappableRequest(
    Guid Id,
    Coordinate PlayerCoordinate
);
