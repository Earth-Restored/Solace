using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Http.HttpResults;
using Solace.AuthServer.Features.Common;
using Solace.AuthServer.Features.XboxLive;
using Solace.Common.Asp.Auth;

namespace Solace.AuthServer.Features.Multiplayer;

[Handler]
[MapPost("multiplayer.minecraft.net/authentication")]
public sealed partial class AuthenticateMultiplayer(
    IHttpContextAccessor httpContextAccessor,
    CryptoSecrets cryptoSecrets,
    TimeProvider timeProvider,
    ILogger<AuthenticateMultiplayer> logger)
{
    [JsonNamingPolicy(JsonKnownNamingPolicy.CamelCase)]
    public sealed record Command(string IdentityPublicKey);

    [JsonNamingPolicy(JsonKnownNamingPolicy.CamelCase)]
    public sealed record Response(string[] Chain);

    private ValueTask<Results<Ok<Response>, UnauthorizedHttpResult, BadRequest>> HandleAsync(
        Command command,
        CancellationToken cancellationToken)
    {
        var httpContext = httpContextAccessor.HttpContext;
        Debug.Assert(httpContext is not null);

        if (string.IsNullOrWhiteSpace(command.IdentityPublicKey) || !IsValidP384PublicKey(command.IdentityPublicKey))
        {
            return ValueTask.FromResult<Results<Ok<Response>, UnauthorizedHttpResult, BadRequest>>(TypedResults.BadRequest());
        }

        if (httpContext.Request.Headers.Authorization.Count is not 1)
        {
            return ValueTask.FromResult<Results<Ok<Response>, UnauthorizedHttpResult, BadRequest>>(TypedResults.Unauthorized());
        }

        var parsedAuth = XboxAuthorizationUtils.Parse(httpContext.Request.Headers.Authorization[0]);
        if (parsedAuth is null)
        {
            return ValueTask.FromResult<Results<Ok<Response>, UnauthorizedHttpResult, BadRequest>>(TypedResults.Unauthorized());
        }

        var multiplayerToken = JwtUtils.Verify<MultiplayerXstsToken>(parsedAuth.Value.TokenString, cryptoSecrets.LiveXapiTokenSecret, logger, timeProvider)?.Data;
        if (multiplayerToken is null)
        {
            var xapiToken = JwtUtils.Verify<XapiToken>(parsedAuth.Value.TokenString, cryptoSecrets.LiveXapiTokenSecret, logger, timeProvider)?.Data;
            if (xapiToken is null)
            {
                return ValueTask.FromResult<Results<Ok<Response>, UnauthorizedHttpResult, BadRequest>>(TypedResults.Unauthorized());
            }

            multiplayerToken = new MultiplayerXstsToken(xapiToken.UserId, xapiToken.Username, xapiToken.UserId);
        }

        var signedChainJwt = CreateSignedChainJwt(cryptoSecrets, multiplayerToken, command.IdentityPublicKey, timeProvider);
        return ValueTask.FromResult<Results<Ok<Response>, UnauthorizedHttpResult, BadRequest>>(TypedResults.Ok(new Response([signedChainJwt])));
    }

    internal static bool IsValidP384PublicKey(string publicKeyBase64)
    {
        try
        {
            var keyBytes = Convert.FromBase64String(publicKeyBase64);
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(keyBytes, out var bytesRead);
            return bytesRead == keyBytes.Length && ecdsa.KeySize == 384;
        }
        catch (FormatException)
        {
            return false;
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    internal static string CreateSignedChainJwt(CryptoSecrets cryptoSecrets, MultiplayerXstsToken token, string clientIdentityPublicKey, TimeProvider timeProvider)
    {
        using var ecdsa = cryptoSecrets.CreateBedrockAuthECDsa();
        var serverPublicKeyBase64 = Convert.ToBase64String(ecdsa.ExportSubjectPublicKeyInfo());
        var nowUnix = timeProvider.GetUtcNow().ToUnixTimeSeconds();

        var headerJson = JsonSerializer.Serialize(new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["alg"] = "ES384",
            ["x5u"] = serverPublicKeyBase64,
        });

        var payloadJson = JsonSerializer.Serialize(new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["nbf"] = nowUnix - 60,
            ["exp"] = nowUnix + 86400,
            ["iat"] = nowUnix,
            ["iss"] = "Solace",
            ["certificateAuthority"] = true,
            ["identityPublicKey"] = clientIdentityPublicKey,
            ["extraData"] = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["XUID"] = XuidUtils.ToNumericString(token.Xid),
                ["identity"] = token.UserId.ToString(),
                ["displayName"] = token.Username,
            },
        });

        var headerEncoded = Base64UrlEncode(Encoding.UTF8.GetBytes(headerJson));
        var payloadEncoded = Base64UrlEncode(Encoding.UTF8.GetBytes(payloadJson));
        var signingInput = $"{headerEncoded}.{payloadEncoded}";

        var signature = ecdsa.SignData(Encoding.UTF8.GetBytes(signingInput), HashAlgorithmName.SHA384, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return $"{signingInput}.{Base64UrlEncode(signature)}";
    }

    private static string Base64UrlEncode(byte[] bytes)
        => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
