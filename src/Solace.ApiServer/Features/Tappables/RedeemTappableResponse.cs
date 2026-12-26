using Solace.ApiServer.Types.Common;

namespace Solace.ApiServer.Features.Tappables;

internal sealed record RedeemTappableResponse(
    Token Token,
    object? Updates
);
