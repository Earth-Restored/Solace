using Solace.WebPortal.Common;

namespace Solace.WebPortal.SecurityHeaders;

internal static class ApiCsrfMiddleware
{
    public static bool IsSafeMethod(string method)
        => HttpMethods.IsGet(method)
        || HttpMethods.IsHead(method)
        || HttpMethods.IsOptions(method)
        || HttpMethods.IsTrace(method);

    public static bool IsRequestAllowed(HttpRequest request)
    {
        if (!request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (IsSafeMethod(request.Method))
        {
            return true;
        }

        return request.Headers.TryGetValue(CsrfConstants.HeaderName, out var headerValues)
            && headerValues.Count is 1
            && string.Equals(headerValues[0], CsrfConstants.HeaderValue, StringComparison.Ordinal);
    }

    public static IApplicationBuilder UseApiCsrfProtection(this IApplicationBuilder app)
        => app.Use(async (context, next) =>
        {
            if (!IsRequestAllowed(context.Request))
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                context.Response.ContentType = "text/plain; charset=utf-8";
                await context.Response.WriteAsync("Missing or invalid CSRF header.");
                return;
            }

            await next(context);
        });
}
