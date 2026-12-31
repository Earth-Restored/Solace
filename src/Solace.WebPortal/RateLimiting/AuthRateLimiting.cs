using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

namespace Solace.WebPortal.RateLimiting;

internal static class AuthRateLimiting
{
    public const int AuthPermitLimit = 15;
    public static readonly TimeSpan AuthWindow = TimeSpan.FromMinutes(1);

    public const int EmailPermitLimit = 5;
    public static readonly TimeSpan EmailWindow = TimeSpan.FromMinutes(5);

    public static AuthRateLimitTier ClassifyRequest(string method, PathString path)
    {
        if (HttpMethods.IsPost(method))
        {
            if (path.Equals("/Account/Register", StringComparison.OrdinalIgnoreCase)
                || path.Equals("/Account/ForgotPassword", StringComparison.OrdinalIgnoreCase)
                || path.Equals("/Account/ResendEmailConfirmation", StringComparison.OrdinalIgnoreCase)
                || path.Equals("/Account/Manage/Email", StringComparison.OrdinalIgnoreCase))
            {
                return AuthRateLimitTier.Email;
            }

            if (path.Equals("/Account/Login", StringComparison.OrdinalIgnoreCase)
                || path.Equals("/Account/LoginWith2fa", StringComparison.OrdinalIgnoreCase)
                || path.Equals("/Account/LoginWithRecoveryCode", StringComparison.OrdinalIgnoreCase)
                || path.Equals("/Account/ResetPassword", StringComparison.OrdinalIgnoreCase)
                || path.Equals("/Account/ConfirmEmail", StringComparison.OrdinalIgnoreCase)
                || path.Equals("/Account/ConfirmEmailChange", StringComparison.OrdinalIgnoreCase)
                || path.Equals("/connect/token", StringComparison.OrdinalIgnoreCase))
            {
                return AuthRateLimitTier.Auth;
            }
        }
        else if (HttpMethods.IsGet(method))
        {
            if (path.Equals("/Account/ConfirmEmail", StringComparison.OrdinalIgnoreCase)
                || path.Equals("/Account/ConfirmEmailChange", StringComparison.OrdinalIgnoreCase))
            {
                return AuthRateLimitTier.Auth;
            }
        }

        return AuthRateLimitTier.None;
    }

    public static void Configure(RateLimiterOptions options)
    {
        options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

        options.OnRejected = async (context, cancellationToken) =>
        {
            TimeSpan? retryAfter = null;
            if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var metadataRetryAfter))
            {
                retryAfter = metadataRetryAfter;
                var seconds = int.Max(1, (int)double.Ceiling(metadataRetryAfter.TotalSeconds));
                context.HttpContext.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
            }

            context.HttpContext.Response.ContentType = "text/plain; charset=utf-8";
            await context.HttpContext.Response.WriteAsync(FormatRetryMessage(retryAfter), cancellationToken);
        };

        options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(httpContext =>
        {
            var tier = ClassifyRequest(httpContext.Request.Method, httpContext.Request.Path);
            if (tier is AuthRateLimitTier.None)
            {
                return RateLimitPartition.GetNoLimiter("none");
            }

            var ip = httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";

            return tier switch
            {
                AuthRateLimitTier.Email => RateLimitPartition.GetSlidingWindowLimiter(
                    $"email:{ip}",
                    _ => new SlidingWindowRateLimiterOptions
                    {
                        PermitLimit = EmailPermitLimit,
                        Window = EmailWindow,
                        SegmentsPerWindow = 5,
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                        QueueLimit = 0,
                        AutoReplenishment = true,
                    }),
                AuthRateLimitTier.Auth => RateLimitPartition.GetSlidingWindowLimiter(
                    $"auth:{ip}",
                    _ => new SlidingWindowRateLimiterOptions
                    {
                        PermitLimit = AuthPermitLimit,
                        Window = AuthWindow,
                        SegmentsPerWindow = 4,
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                        QueueLimit = 0,
                        AutoReplenishment = true,
                    }),
                _ => RateLimitPartition.GetNoLimiter("none"),
            };
        });
    }

    internal static string FormatRetryMessage(TimeSpan? retryAfter)
    {
        if (retryAfter is null)
        {
            return "Too many requests. Please try again later.";
        }

        var totalSeconds = int.Max(1, (int)double.Ceiling(retryAfter.Value.TotalSeconds));
        if (totalSeconds < 60)
        {
            return totalSeconds is 1
                ? "Too many requests. Please try again in 1 second."
                : string.Create(CultureInfo.InvariantCulture, $"Too many requests. Please try again in {totalSeconds} seconds.");
        }

        var minutes = (int)double.Ceiling(totalSeconds / 60.0);
        return minutes is 1
            ? "Too many requests. Please try again in 1 minute."
            : string.Create(CultureInfo.InvariantCulture, $"Too many requests. Please try again in {minutes} minutes.");
    }
}
