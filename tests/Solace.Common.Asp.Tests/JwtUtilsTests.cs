using System.Collections.Immutable;
using Microsoft.Extensions.Logging.Abstractions;
using Solace.Common.Asp.Auth;

namespace Solace.Common.Asp.Tests;

public sealed class JwtUtilsTests
{
    public sealed record TestTokenData(string UserId, string Role) : ITokenData<TestTokenData>;

    private static readonly ImmutableArray<byte> Secret = [.. Enumerable.Repeat((byte)0x42, 32)];
    private static readonly ImmutableArray<byte> WrongSecret = [.. Enumerable.Repeat((byte)0x99, 32)];

    [Test]
    public async Task SignAndVerify_ValidToken_ReturnsDeserializedData()
    {
        var data = new TestTokenData("user123", "admin");
        var validity = ValidityDatePair.Create(60, TimeProvider.System);

        var tokenString = JwtUtils.Sign(data, Secret, validity);
        await Assert.That(tokenString).IsNotNull();

        var verifiedToken = JwtUtils.Verify<TestTokenData>(tokenString, Secret, NullLogger.Instance, TimeProvider.System);

        await Assert.That(verifiedToken).IsNotNull();
        await Assert.That(verifiedToken!.Data.UserId).IsEqualTo("user123");
        await Assert.That(verifiedToken.Data.Role).IsEqualTo("admin");
        await Assert.That(verifiedToken.Expired).IsFalse();
    }

    [Test]
    public async Task Verify_WrongSecret_ReturnsNull()
    {
        var data = new TestTokenData("user123", "admin");
        var validity = ValidityDatePair.Create(60, TimeProvider.System);

        var tokenString = JwtUtils.Sign(data, Secret, validity);
        var verifiedToken = JwtUtils.Verify<TestTokenData>(tokenString, WrongSecret, NullLogger.Instance, TimeProvider.System);

        await Assert.That(verifiedToken).IsNull();
    }

    [Test]
    public async Task Verify_ExpiredToken_ReturnsNullWhenAllowExpiredFalse()
    {
        var data = new TestTokenData("user123", "admin");
        var past = DateTimeOffset.UtcNow.AddHours(-2);
        var validity = new ValidityDatePair(past, past.AddMinutes(30));

        var tokenString = JwtUtils.Sign(data, Secret, validity);
        var verifiedToken = JwtUtils.Verify<TestTokenData>(tokenString, Secret, NullLogger.Instance, TimeProvider.System, allowExpired: false);

        await Assert.That(verifiedToken).IsNull();
    }

    [Test]
    public async Task Verify_ExpiredToken_ReturnsTokenWhenAllowExpiredTrue()
    {
        var data = new TestTokenData("user123", "admin");
        var past = DateTimeOffset.UtcNow.AddHours(-2);
        var validity = new ValidityDatePair(past, past.AddMinutes(30));

        var tokenString = JwtUtils.Sign(data, Secret, validity);
        var verifiedToken = JwtUtils.Verify<TestTokenData>(tokenString, Secret, NullLogger.Instance, TimeProvider.System, allowExpired: true);

        await Assert.That(verifiedToken).IsNotNull();
        await Assert.That(verifiedToken!.Data.UserId).IsEqualTo("user123");
        await Assert.That(verifiedToken.Expired).IsTrue();
    }

    [Test]
    public async Task Verify_InvalidJwtSignature_ReturnsNull()
    {
        var malformedToken = "eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.eyJpYXQiOjE2MDAwMDAwMDB9.invalid_signature";
        var verifiedToken = JwtUtils.Verify<TestTokenData>(malformedToken, Secret, NullLogger.Instance, TimeProvider.System);
        await Assert.That(verifiedToken).IsNull();
    }

    [Test]
    public async Task Sign_AllOverloads_VerifySuccessfully()
    {
        var secretBytes = Secret.ToArray();
        var data = new TestTokenData("user456", "editor");
        var validity = ValidityDatePair.Create(60, TimeProvider.System);
        var tokenObj = new Token<TestTokenData>(validity.Issued, validity.Expires, false, data);

        var jwt1 = JwtUtils.Sign(tokenObj, secretBytes);
        var jwt2 = JwtUtils.Sign(data, secretBytes, validity);
        var jwt3 = JwtUtils.Sign(tokenObj, Secret);

        foreach (var jwt in (string[])[jwt1, jwt2, jwt3])
        {
            var verified = JwtUtils.Verify<TestTokenData>(jwt, Secret, NullLogger.Instance, TimeProvider.System);
            await Assert.That(verified).IsNotNull();
            await Assert.That(verified!.Data).IsEqualTo(data);
            await Assert.That(verified.Expired).IsFalse();
        }
    }

    [Test]
    public async Task Verify_NonExpiredTokenWithAllowExpiredTrue_SetsExpiredFalse()
    {
        var data = new TestTokenData("user789", "user");
        var validity = ValidityDatePair.Create(60, TimeProvider.System);

        var tokenString = JwtUtils.Sign(data, Secret, validity);
        var verified = JwtUtils.Verify<TestTokenData>(tokenString, Secret, NullLogger.Instance, TimeProvider.System, allowExpired: true);

        await Assert.That(verified).IsNotNull();
        await Assert.That(verified!.Expired).IsFalse();
    }

    [Test]
    public async Task Verify_NotYetValidToken_ReturnsNull()
    {
        var data = new TestTokenData("future", "user");
        var future = DateTimeOffset.UtcNow.AddHours(1);
        var validity = new ValidityDatePair(future, future.AddHours(1));

        var tokenString = JwtUtils.Sign(data, Secret, validity);
        var verified = JwtUtils.Verify<TestTokenData>(tokenString, Secret, NullLogger.Instance, TimeProvider.System, allowExpired: false);

        await Assert.That(verified).IsNull();
    }

    [Test]
    public async Task Verify_MissingOrMalformedClaims_ReturnsNull()
    {
        var signingKey = new Microsoft.IdentityModel.Tokens.SymmetricSecurityKey([.. Secret]) { KeyId = "solace-kid-v1" };
        var credentials = new Microsoft.IdentityModel.Tokens.SigningCredentials(signingKey, Microsoft.IdentityModel.Tokens.SecurityAlgorithms.HmacSha256);
        var handler = new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler();
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
        var exp = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);

        // Missing data claim
        var missingDataJwt = handler.WriteToken(new System.IdentityModel.Tokens.Jwt.JwtSecurityToken(
            [with(credentials)],
            [with([new System.Security.Claims.Claim("iat", now), new System.Security.Claims.Claim("exp", exp)])]));
        await Assert.That(JwtUtils.Verify<TestTokenData>(missingDataJwt, Secret, NullLogger.Instance, TimeProvider.System, allowExpired: true)).IsNull();

        // Malformed JSON in data claim
        var badJsonJwt = handler.WriteToken(new System.IdentityModel.Tokens.Jwt.JwtSecurityToken(
            [with(credentials)],
            [with([new System.Security.Claims.Claim("iat", now), new System.Security.Claims.Claim("exp", exp), new System.Security.Claims.Claim("data", "{not-json")])]));
        await Assert.That(JwtUtils.Verify<TestTokenData>(badJsonJwt, Secret, NullLogger.Instance, TimeProvider.System, allowExpired: true)).IsNull();

        // Null JSON in data claim
        var nullJsonJwt = handler.WriteToken(new System.IdentityModel.Tokens.Jwt.JwtSecurityToken(
            [with(credentials)],
            [with([new System.Security.Claims.Claim("iat", now), new System.Security.Claims.Claim("exp", exp), new System.Security.Claims.Claim("data", "null")])]));
        await Assert.That(JwtUtils.Verify<TestTokenData>(nullJsonJwt, Secret, NullLogger.Instance, TimeProvider.System, allowExpired: true)).IsNull();

        // Non-numeric iat
        var badIatJwt = handler.WriteToken(new System.IdentityModel.Tokens.Jwt.JwtSecurityToken(
            [with(credentials)],
            [with([new System.Security.Claims.Claim("iat", "abc"), new System.Security.Claims.Claim("exp", exp), new System.Security.Claims.Claim("data", "{}")])]));
        await Assert.That(JwtUtils.Verify<TestTokenData>(badIatJwt, Secret, NullLogger.Instance, TimeProvider.System, allowExpired: true)).IsNull();
    }
}
