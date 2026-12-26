using Solace.ApiServer.Types.Common;

namespace Solace.ApiServer.Features.Tokens;

internal sealed record TokensResponse(
    Dictionary<Guid, Token> Tokens
);
