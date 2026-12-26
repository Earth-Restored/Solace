using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Http.HttpResults;
using Solace.ApiServer.Utils;
using Solace.Common.Asp.Auth;
using Solace.Db.Earth;

namespace Solace.ApiServer.Features.Signin;

[Handler]
[MapPost("1/api/v1.1/player/profile/{profileID}")]
internal static partial class SignInPrefixed
{
    private static ValueTask<Results<Ok<EarthApiResponse<SignInResponse>>, BadRequest>> HandleAsync(
        [AsParameters] SignIn.Command command,
        EarthDbContext earthDb,
        IConfiguration configuration,
        CryptoSecrets cryptoSecrets,
        TimeProvider timeProvider,
        ILogger<SignIn> logger,
        CancellationToken cancellationToken)
        => SignIn.ExecuteAsync(command, earthDb, configuration, cryptoSecrets, timeProvider, logger, cancellationToken);
}
