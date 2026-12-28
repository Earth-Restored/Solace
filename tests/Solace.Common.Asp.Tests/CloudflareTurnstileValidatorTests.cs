using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Solace.Common.Asp.Captcha;

namespace Solace.Common.Asp.Tests;

public sealed class CloudflareTurnstileValidatorTests
{
    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => handler(request, cancellationToken);
    }

    private static CloudflareTurnstileValidator CreateValidator(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler,
        string? siteKey = "site-key-123",
        string? secretKey = "secret-key-456")
    {
        var httpClient = new HttpClient(new StubHttpMessageHandler(handler));
        var options = Options.Create(new CaptchaConfiguration
        {
            CloudflareTurnstileSiteKey = siteKey,
            CloudflareTurnstileSecretKey = secretKey,
        });
        return new CloudflareTurnstileValidator(httpClient, options, NullLogger<CloudflareTurnstileValidator>.Instance);
    }

    [Test]
    public async Task ManagerScript_InterpolatesSiteKey()
    {
        var validator = CreateValidator((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)), siteKey: "my-site-key");

        await Assert.That(validator.FormFieldName).IsEqualTo("cf-turnstile-response");
        await Assert.That(validator.ManagerScript).Contains("sitekey: \"my-site-key\"");
    }

    [Test]
    [Arguments(null)]
    [Arguments("")]
    [Arguments("   ")]
    public async Task ValidateAsync_NullOrWhitespaceToken_ReturnsFalseWithoutCallingHttp(string? token)
    {
        var called = false;
        var validator = CreateValidator((_, _) =>
        {
            called = true;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        });

        var result = await validator.ValidateAsync(token);

        await Assert.That(result).IsFalse();
        await Assert.That(called).IsFalse();
    }

    [Test]
    public async Task ValidateAsync_MissingSecretKey_ReturnsFalseWithoutCallingHttp()
    {
        var called = false;
        var validator = CreateValidator((_, _) =>
        {
            called = true;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        }, secretKey: "   ");

        var result = await validator.ValidateAsync("valid-token");

        await Assert.That(result).IsFalse();
        await Assert.That(called).IsFalse();
    }

    [Test]
    public async Task ValidateAsync_SuccessResponse_SendsFormParametersAndReturnsTrue()
    {
        string? capturedBody = null;
        var validator = CreateValidator(async (req, ct) =>
        {
            capturedBody = await req.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"success":true}""", Encoding.UTF8, "application/json"),
            };
        });

        var result = await validator.ValidateAsync("tok-1", "1.2.3.4");

        await Assert.That(result).IsTrue();
        await Assert.That(capturedBody).IsNotNull();
        await Assert.That(capturedBody!).Contains("secret=secret-key-456");
        await Assert.That(capturedBody!).Contains("response=tok-1");
        await Assert.That(capturedBody!).Contains("remoteip=1.2.3.4");
    }

    [Test]
    public async Task ValidateAsync_FailureResponseWithErrorCodes_ReturnsFalse()
    {
        var validator = CreateValidator((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"success":false,"error-codes":["invalid-input-response"]}""", Encoding.UTF8, "application/json"),
        }));

        var result = await validator.ValidateAsync("bad-token");

        await Assert.That(result).IsFalse();
    }

    [Test]
    public async Task ValidateAsync_NonSuccessStatusCode_ReturnsFalse()
    {
        var validator = CreateValidator((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)));

        var result = await validator.ValidateAsync("tok-1");

        await Assert.That(result).IsFalse();
    }

    [Test]
    public async Task ValidateAsync_NullJsonPayload_ReturnsFalse()
    {
        var validator = CreateValidator((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("null", Encoding.UTF8, "application/json"),
        }));

        var result = await validator.ValidateAsync("tok-1");

        await Assert.That(result).IsFalse();
    }

    [Test]
    public async Task ValidateAsync_HttpRequestException_ReturnsFalse()
    {
        var validator = CreateValidator((_, _) => throw new HttpRequestException("Network failure"));

        var result = await validator.ValidateAsync("tok-1");

        await Assert.That(result).IsFalse();
    }
}
