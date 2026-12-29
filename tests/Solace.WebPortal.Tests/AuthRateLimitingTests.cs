using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Solace.WebPortal.RateLimiting;

namespace Solace.WebPortal.Tests;

public sealed class AuthRateLimitingTests
{
    [Test]
    public async Task ClassifyRequest_AssignsExpectedTiers()
    {
        // Email-sending POST routes use the stricter Email tier
        await Assert.That(AuthRateLimiting.ClassifyRequest("POST", "/Account/Register")).IsEqualTo(AuthRateLimitTier.Email);
        await Assert.That(AuthRateLimiting.ClassifyRequest("POST", "/Account/ForgotPassword")).IsEqualTo(AuthRateLimitTier.Email);
        await Assert.That(AuthRateLimiting.ClassifyRequest("POST", "/Account/ResendEmailConfirmation")).IsEqualTo(AuthRateLimitTier.Email);
        await Assert.That(AuthRateLimiting.ClassifyRequest("POST", "/Account/Manage/Email")).IsEqualTo(AuthRateLimitTier.Email);

        // Credential & confirmation routes use the Auth tier
        await Assert.That(AuthRateLimiting.ClassifyRequest("POST", "/Account/Login")).IsEqualTo(AuthRateLimitTier.Auth);
        await Assert.That(AuthRateLimiting.ClassifyRequest("POST", "/Account/LoginWith2fa")).IsEqualTo(AuthRateLimitTier.Auth);
        await Assert.That(AuthRateLimiting.ClassifyRequest("POST", "/Account/LoginWithRecoveryCode")).IsEqualTo(AuthRateLimitTier.Auth);
        await Assert.That(AuthRateLimiting.ClassifyRequest("POST", "/Account/ResetPassword")).IsEqualTo(AuthRateLimitTier.Auth);
        await Assert.That(AuthRateLimiting.ClassifyRequest("GET", "/Account/ConfirmEmail")).IsEqualTo(AuthRateLimitTier.Auth);
        await Assert.That(AuthRateLimiting.ClassifyRequest("GET", "/Account/ConfirmEmailChange")).IsEqualTo(AuthRateLimitTier.Auth);
        await Assert.That(AuthRateLimiting.ClassifyRequest("POST", "/connect/token")).IsEqualTo(AuthRateLimitTier.Auth);

        // Page GET loads and unrelated routes are not rate-limited
        await Assert.That(AuthRateLimiting.ClassifyRequest("GET", "/Account/Login")).IsEqualTo(AuthRateLimitTier.None);
        await Assert.That(AuthRateLimiting.ClassifyRequest("GET", "/Account/Register")).IsEqualTo(AuthRateLimitTier.None);
        await Assert.That(AuthRateLimiting.ClassifyRequest("GET", "/")).IsEqualTo(AuthRateLimitTier.None);
        await Assert.That(AuthRateLimiting.ClassifyRequest("GET", "/api/players")).IsEqualTo(AuthRateLimitTier.None);
    }

    [Test]
    public async Task GlobalLimiter_EnforcesPerIpLimitOnAuthAndEmailRoutes()
    {
        var options = new RateLimiterOptions();
        AuthRateLimiting.Configure(options);

        using var limiter = options.GlobalLimiter!;

        var emailContext = new DefaultHttpContext();
        emailContext.Request.Method = "POST";
        emailContext.Request.Path = "/Account/ForgotPassword";
        emailContext.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.10");

        for (var i = 0; i < AuthRateLimiting.EmailPermitLimit; i++)
        {
            using var lease = await limiter.AcquireAsync(emailContext);
            await Assert.That(lease.IsAcquired).IsTrue();
        }

        using (var rejectedLease = await limiter.AcquireAsync(emailContext))
        {
            await Assert.That(rejectedLease.IsAcquired).IsFalse();
        }

        // A different IP is unaffected
        var otherIpContext = new DefaultHttpContext();
        otherIpContext.Request.Method = "POST";
        otherIpContext.Request.Path = "/Account/ForgotPassword";
        otherIpContext.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.11");

        using (var otherLease = await limiter.AcquireAsync(otherIpContext))
        {
            await Assert.That(otherLease.IsAcquired).IsTrue();
        }
    }

    [Test]
    public async Task FormatRetryMessage_FormatsWaitDuration()
    {
        await Assert.That(AuthRateLimiting.FormatRetryMessage(null))
            .IsEqualTo("Too many requests. Please try again later.");
        await Assert.That(AuthRateLimiting.FormatRetryMessage(TimeSpan.FromSeconds(1)))
            .IsEqualTo("Too many requests. Please try again in 1 second.");
        await Assert.That(AuthRateLimiting.FormatRetryMessage(TimeSpan.FromSeconds(45)))
            .IsEqualTo("Too many requests. Please try again in 45 seconds.");
        await Assert.That(AuthRateLimiting.FormatRetryMessage(TimeSpan.FromSeconds(60)))
            .IsEqualTo("Too many requests. Please try again in 1 minute.");
        await Assert.That(AuthRateLimiting.FormatRetryMessage(TimeSpan.FromSeconds(125)))
            .IsEqualTo("Too many requests. Please try again in 3 minutes.");
    }
}
