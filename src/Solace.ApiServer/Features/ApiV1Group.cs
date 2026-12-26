using Immediate.Apis.Shared;

namespace Solace.ApiServer.Features;

[RouteGroup("1/api/v1.1")]
internal sealed partial class ApiV1Group
{
    private static void CustomizeGroup(RouteGroupBuilder group)
        => group.RequireAuthorization();
}
