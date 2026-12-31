using Microsoft.AspNetCore.Http;
using Solace.WebPortal.Common;
using Solace.WebPortal.SecurityHeaders;

namespace Solace.WebPortal.Tests;

public sealed class ApiCsrfMiddlewareTests
{
    [Test]
    public async Task IsRequestAllowed_AllowsSafeMethodsAndNonApiRoutesWithoutHeader()
    {
        var getApi = new DefaultHttpContext();
        getApi.Request.Method = "GET";
        getApi.Request.Path = "/api/players";
        await Assert.That(ApiCsrfMiddleware.IsRequestAllowed(getApi.Request)).IsTrue();

        var headApi = new DefaultHttpContext();
        headApi.Request.Method = "HEAD";
        headApi.Request.Path = "/api/players";
        await Assert.That(ApiCsrfMiddleware.IsRequestAllowed(headApi.Request)).IsTrue();

        var postAccount = new DefaultHttpContext();
        postAccount.Request.Method = "POST";
        postAccount.Request.Path = "/Account/Login";
        await Assert.That(ApiCsrfMiddleware.IsRequestAllowed(postAccount.Request)).IsTrue();

        var postToken = new DefaultHttpContext();
        postToken.Request.Method = "POST";
        postToken.Request.Path = "/connect/token";
        await Assert.That(ApiCsrfMiddleware.IsRequestAllowed(postToken.Request)).IsTrue();
    }

    [Test]
    public async Task IsRequestAllowed_RejectsMutatingApiRequestsWithoutValidCsrfHeader()
    {
        foreach (var (method, path) in new[]
        {
            ("POST", "/api/data/delete-all"),
            ("POST", "/api/players/00000000-0000-0000-0000-000000000001/link"),
            ("POST", "/api/store/data/reset"),
            ("PUT", "/api/roles"),
            ("DELETE", "/api/roles/1"),
            ("PATCH", "/api/users/1"),
        })
        {
            var missingHeader = new DefaultHttpContext();
            missingHeader.Request.Method = method;
            missingHeader.Request.Path = path;
            await Assert.That(ApiCsrfMiddleware.IsRequestAllowed(missingHeader.Request)).IsFalse();

            var wrongHeader = new DefaultHttpContext();
            wrongHeader.Request.Method = method;
            wrongHeader.Request.Path = path;
            wrongHeader.Request.Headers[CsrfConstants.HeaderName] = "0";
            await Assert.That(ApiCsrfMiddleware.IsRequestAllowed(wrongHeader.Request)).IsFalse();

            var validHeader = new DefaultHttpContext();
            validHeader.Request.Method = method;
            validHeader.Request.Path = path;
            validHeader.Request.Headers[CsrfConstants.HeaderName] = CsrfConstants.HeaderValue;
            await Assert.That(ApiCsrfMiddleware.IsRequestAllowed(validHeader.Request)).IsTrue();
        }
    }
}
