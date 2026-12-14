using System.Globalization;
using Microsoft.AspNetCore.Http;

namespace Solace.ServiceDefaults;

public sealed class HttpContextTimeProvider : TimeProvider
{
    public const string TimeOffsetHeaderName = "X-Test-Time-Offset";

    private readonly IHttpContextAccessor _httpContextAccessor;

    public HttpContextTimeProvider(IHttpContextAccessor httpContextAccessor)
    {
        _httpContextAccessor = httpContextAccessor;
    }

    public override DateTimeOffset GetUtcNow()
    {
        var now = System.GetUtcNow();

        var httpContext = _httpContextAccessor.HttpContext;
        if (httpContext is not null
            && httpContext.Request.Headers.TryGetValue(TimeOffsetHeaderName, out var headerValues)
            && TimeSpan.TryParse(headerValues.ToString(), CultureInfo.InvariantCulture, out var offset))
        {
            return now + offset;
        }

        return now;
    }
}
