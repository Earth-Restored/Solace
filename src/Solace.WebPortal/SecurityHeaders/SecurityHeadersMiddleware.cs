namespace Solace.WebPortal.SecurityHeaders;

internal static class SecurityHeadersMiddleware
{
    public static string BuildContentSecurityPolicy(string? authServerEndpoint = null, bool isDevelopment = false)
    {
        var formAction = "'self'";
        if (Uri.TryCreate(authServerEndpoint, UriKind.Absolute, out var authUri)
            && (authUri.Scheme == Uri.UriSchemeHttp || authUri.Scheme == Uri.UriSchemeHttps))
        {
            var origin = authUri.GetLeftPart(UriPartial.Authority);
            formAction = $"'self' {origin}";
        }

        var connectSrc = isDevelopment
            ? "'self' blob: data: ws: wss: http://localhost:* https://localhost:* https://challenges.cloudflare.com https://cjrtnc.leaningtech.com"
            : "'self' blob: data: https://challenges.cloudflare.com https://cjrtnc.leaningtech.com";

        return
            "default-src 'self'; " +
            "base-uri 'self'; " +
            "object-src 'none'; " +
            "frame-ancestors 'none'; " +
            $"form-action {formAction}; " +
            "script-src 'self' 'unsafe-inline' 'wasm-unsafe-eval' https://challenges.cloudflare.com https://cjrtnc.leaningtech.com https://unpkg.com; " +
            "style-src 'self' 'unsafe-inline'; " +
            "img-src 'self' data: blob:; " +
            "font-src 'self' data:; " +
            $"connect-src {connectSrc}; " +
            "worker-src 'self' blob:; " +
            "frame-src 'self' https://challenges.cloudflare.com"; // allow cloudlflare captcha
    }

    public static void Apply(IHeaderDictionary headers, string contentSecurityPolicy)
    {
        headers.TryAdd("X-Content-Type-Options", "nosniff");
        headers.TryAdd("X-Frame-Options", "DENY");
        headers.TryAdd("Referrer-Policy", "strict-origin-when-cross-origin");
        headers.TryAdd("Permissions-Policy", "camera=(), microphone=(), geolocation=()");
        headers.TryAdd("Content-Security-Policy", contentSecurityPolicy);
    }

    public static IApplicationBuilder UseSecurityHeaders(this IApplicationBuilder app, string? authServerEndpoint, bool isDevelopment)
    {
        var csp = BuildContentSecurityPolicy(authServerEndpoint, isDevelopment);
        return app.Use((context, next) =>
        {
            Apply(context.Response.Headers, csp);
            return next(context);
        });
    }
}
