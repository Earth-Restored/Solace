using Solace.ApiServer.Types.Common;

namespace Solace.ApiServer.Features.Tokens;

internal sealed record RedeemedPlayerTokenResponse(
    Token Token,
    IReadOnlyDictionary<string, int?> Updates
);
