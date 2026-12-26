namespace Solace.ApiServer.Features.Signin;

internal sealed record SignInResponse(
    string AuthenticationToken,
    string BasePath,
    object ClientProperties,
    object? MixedReality,
    object? MrToken,
    object? Streams,
    object Tokens,
    object Updates
);
