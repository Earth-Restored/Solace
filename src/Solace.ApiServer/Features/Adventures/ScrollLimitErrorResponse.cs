namespace Solace.ApiServer.Features.Adventures;

internal sealed record ScrollLimitErrorResponse(
    string ErrorCode,
    string Message
);
