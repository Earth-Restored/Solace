using System.Buffers.Binary;
using System.Buffers.Text;
using System.Security.Cryptography;

namespace Solace.ApiServer.Authentication;

public static class GenoaToken
{
    private const byte CurrentVersion = 1;
    private const int PayloadLength = 1 + 16 + 8; // version + Guid + expirationUtcTicks
    private const int SignatureLength = 32; // HMAC-SHA256
    private const int TokenByteLength = PayloadLength + SignatureLength; // 57 bytes -> 76 Base64Url chars
    private const int EncodedTokenLength = 76;

    public static string Create(Guid userId, DateTimeOffset expiresAt, ReadOnlySpan<byte> secret)
    {
        Span<byte> buffer = stackalloc byte[TokenByteLength];
        buffer[0] = CurrentVersion;
        userId.TryWriteBytes(buffer.Slice(1, 16));
        BinaryPrimitives.WriteInt64LittleEndian(buffer.Slice(17, 8), expiresAt.UtcTicks);
        HMACSHA256.HashData(secret, buffer[..PayloadLength], buffer[PayloadLength..]);

        return Base64Url.EncodeToString(buffer);
    }

    public static bool TryValidate(
        ReadOnlySpan<char> token,
        ReadOnlySpan<byte> secret,
        DateTimeOffset now,
        out Guid userId,
        out DateTimeOffset expiration)
    {
        if (token.Length != EncodedTokenLength)
        {
            userId = default;
            expiration = default;
            return false;
        }

        Span<byte> buffer = stackalloc byte[TokenByteLength];
        if (!Base64Url.TryDecodeFromChars(token, buffer, out var bytesWritten) || bytesWritten != TokenByteLength)
        {
            userId = default;
            expiration = default;
            return false;
        }

        if (buffer[0] != CurrentVersion)
        {
            userId = default;
            expiration = default;
            return false;
        }

        Span<byte> expectedMac = stackalloc byte[SignatureLength];
        HMACSHA256.HashData(secret, buffer[..PayloadLength], expectedMac);
        if (!CryptographicOperations.FixedTimeEquals(buffer[PayloadLength..], expectedMac))
        {
            userId = default;
            expiration = default;
            return false;
        }

        var expirationTicks = BinaryPrimitives.ReadInt64LittleEndian(buffer.Slice(17, 8));
        if (expirationTicks < DateTimeOffset.MinValue.Ticks || expirationTicks > DateTimeOffset.MaxValue.Ticks)
        {
            userId = default;
            expiration = default;
            return false;
        }

        expiration = new DateTimeOffset(expirationTicks, TimeSpan.Zero);
        if (expiration < now)
        {
            userId = default;
            return false;
        }

        userId = new Guid(buffer.Slice(1, 16));
        return true;
    }
}
