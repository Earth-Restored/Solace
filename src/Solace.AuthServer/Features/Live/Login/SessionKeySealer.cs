using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;

namespace Solace.AuthServer.Features.Live.Login;

public static class SessionKeySealer
{
    public const int SessionKeyLength = 24;
    private const int NonceLength = 12;
    private const int TagLength = 16;
    private const int SealedPayloadLength = NonceLength + TagLength + SessionKeyLength;

    private static ReadOnlySpan<byte> KeyDerivationDomain => "solace-live-session-key-seal"u8;

    public static byte[] GenerateSessionKey()
        => RandomNumberGenerator.GetBytes(SessionKeyLength);

    public static string Seal(ReadOnlySpan<byte> sessionKey, ImmutableArray<byte> serverSecret)
    {
        if (sessionKey.Length is not SessionKeyLength)
        {
            throw new ArgumentException($"Session key must be {SessionKeyLength} bytes.", nameof(sessionKey));
        }

        Span<byte> aesKey = stackalloc byte[32];
        DeriveSealingKey(serverSecret, aesKey);

        Span<byte> payload = stackalloc byte[SealedPayloadLength];
        var nonce = payload[..NonceLength];
        var tag = payload.Slice(NonceLength, TagLength);
        var ciphertext = payload[(NonceLength + TagLength)..];

        RandomNumberGenerator.Fill(nonce);

        using var aesGcm = new AesGcm(aesKey, TagLength);
        aesGcm.Encrypt(nonce, sessionKey, ciphertext, tag);

        CryptographicOperations.ZeroMemory(aesKey);
        return Convert.ToBase64String(payload);
    }

    public static bool TryUnseal(string? sealedSessionKey, ImmutableArray<byte> serverSecret, [NotNullWhen(true)] out byte[]? sessionKey)
    {
        sessionKey = null;
        if (string.IsNullOrEmpty(sealedSessionKey))
        {
            return false;
        }

        Span<byte> payload = stackalloc byte[SealedPayloadLength];
        if (!Convert.TryFromBase64String(sealedSessionKey, payload, out var bytesWritten)
            || bytesWritten != SealedPayloadLength)
        {
            return false;
        }

        Span<byte> aesKey = stackalloc byte[32];
        DeriveSealingKey(serverSecret, aesKey);

        var nonce = payload[..NonceLength];
        var tag = payload.Slice(NonceLength, TagLength);
        var ciphertext = payload[(NonceLength + TagLength)..];
        var plaintext = new byte[SessionKeyLength];

        try
        {
            using var aesGcm = new AesGcm(aesKey, TagLength);
            aesGcm.Decrypt(nonce, ciphertext, tag, plaintext);
            sessionKey = plaintext;
            return true;
        }
        catch (CryptographicException)
        {
            CryptographicOperations.ZeroMemory(plaintext);
            return false;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(aesKey);
        }
    }

    private static void DeriveSealingKey(ImmutableArray<byte> serverSecret, Span<byte> destination)
        => HMACSHA256.HashData(serverSecret.AsSpan(), KeyDerivationDomain, destination);
}
