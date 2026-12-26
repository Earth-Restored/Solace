namespace Solace.ApiServer.Features.Signin;

internal sealed record SigninRequest(
    double Latitude,
    double Longitude,
    string DeviceId,
    string DeviceOS,
    string DeviceToken,
    string Language,
    string SessionTicket,
    object Streams
);
