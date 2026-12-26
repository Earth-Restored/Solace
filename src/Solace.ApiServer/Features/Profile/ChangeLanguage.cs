using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Solace.ApiServer.Features.Profile;

[Handler]
[MapPost("player/profile/language")]
[MapGroup<ApiV1Group>]
internal static partial class ChangeLanguage
{
    internal readonly record struct Command;

    private static ValueTask<Ok> HandleAsync(
        [AsParameters] Command command,
        CancellationToken cancellationToken)
    {
        _ = (command, cancellationToken);
        return ValueTask.FromResult(TypedResults.Ok());
    }
}
