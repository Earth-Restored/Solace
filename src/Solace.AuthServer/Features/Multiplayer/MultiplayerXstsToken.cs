using Solace.Common.Asp.Auth;

namespace Solace.AuthServer.Features.Multiplayer;

public sealed record MultiplayerXstsToken(
    Guid UserId,
    string Username,
    Guid Xid
) : ITokenData<MultiplayerXstsToken>;
