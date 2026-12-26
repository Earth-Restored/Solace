using Solace.ApiServer.Types.Common;

namespace Solace.ApiServer.Features.Adventures;

internal sealed record ActivateScrollRequest(
    Coordinate Coordinate,
    Guid? InstanceId = null,
    Guid[]? ScrollsToDeactivate = null
);
