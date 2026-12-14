using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

namespace Solace.AuthServer.Features.PlayfabApi.Inventory;

public sealed class PlayfabReceiptService : IDisposable
{
    private readonly RSA _rsa;

    public string CertificatePem { get; }

    public string Thumbprint { get; }

    public PlayfabReceiptService(TimeProvider timeProvider)
    {
        _rsa = RSA.Create(2048);

        var certRequest = new CertificateRequest(
            "CN=PlayFab Receipt Issuer",
            _rsa,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1
        );

        var now = timeProvider.GetUtcNow();
        using var cert = certRequest.CreateSelfSigned(now.AddDays(-1), now.AddYears(10));

        CertificatePem = cert.ExportCertificatePem();

        Span<byte> sha1Hash = stackalloc byte[20];
#pragma warning disable CA5350 // Do Not Use Weak Cryptographic Algorithms - required by client x5t SHA-1 thumbprint check
        SHA1.HashData(cert.RawData, sha1Hash);
#pragma warning restore CA5350 // Do Not Use Weak Cryptographic Algorithms
        Thumbprint = Base64UrlEncode(sha1Hash);
    }

    public string SignReceiptJwt<TPayload>(TPayload payload)
    {
        var headerJson = JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["alg"] = "RS256",
            ["typ"] = "JWT",
            ["x5t"] = Thumbprint,
        });

        var payloadJson = JsonSerializer.SerializeToUtf8Bytes(payload);

        var headerB64 = Base64UrlEncode(headerJson);
        var payloadB64 = Base64UrlEncode(payloadJson);
        var signingInput = $"{headerB64}.{payloadB64}";

        var signature = _rsa.SignData(
            Encoding.ASCII.GetBytes(signingInput),
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1
        );

        return $"{signingInput}.{Base64UrlEncode(signature)}";
    }

    public void Dispose()
        => _rsa.Dispose();

    private static string Base64UrlEncode(ReadOnlySpan<byte> data)
        => Convert.ToBase64String(data)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
}
