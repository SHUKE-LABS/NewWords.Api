using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Options;
using NewWords.Api.Exceptions;
using NewWords.Api.Models;
using NewWords.Api.Services;
using Xunit;

namespace NewWords.Api.Tests.Services;

public class ResendEmailSenderTests
{
    [Fact]
    public async Task SendAsync_PostsResendPayloadWithBearerToken()
    {
        var handler = new RecordingHandler(new HttpResponseMessage(HttpStatusCode.OK));
        using var httpClient = new HttpClient(handler);
        var sender = new ResendEmailSender(
            httpClient,
            Options.Create(new EmailVerificationOptions
            {
                ApiKey = "resend-test-key",
                FromAddress = "noreply@example.test",
                FromName = "NewWords",
            }));

        await sender.SendAsync("alice@example.test", "Subject", "<p>HTML</p>", "Text");

        handler.Request.Should().NotBeNull();
        handler.Request!.RequestUri!.ToString().Should().Be("https://api.resend.com/emails");
        handler.Request.Headers.Authorization!.Scheme.Should().Be("Bearer");
        handler.Request.Headers.Authorization.Parameter.Should().Be("resend-test-key");
        var body = JsonSerializer.Deserialize<JsonElement>(handler.Body!);
        body.GetProperty("from").GetString().Should().Be("NewWords <noreply@example.test>");
        body.GetProperty("to")[0].GetString().Should().Be("alice@example.test");
        body.GetProperty("subject").GetString().Should().Be("Subject");
        body.GetProperty("html").GetString().Should().Be("<p>HTML</p>");
        body.GetProperty("text").GetString().Should().Be("Text");
    }

    [Fact]
    public async Task SendAsync_WithMissingConfigurationThrowsHandledError()
    {
        var handler = new RecordingHandler(new HttpResponseMessage(HttpStatusCode.OK));
        using var httpClient = new HttpClient(handler);
        var sender = new ResendEmailSender(
            httpClient,
            Options.Create(new EmailVerificationOptions()));

        var act = () => sender.SendAsync("alice@example.test", "Subject", "<p>HTML</p>", "Text");

        await act.Should().ThrowAsync<BusinessException>()
            .WithMessage("Email verification is not configured. Set EmailVerification:ApiKey and FromAddress.");
        handler.Request.Should().BeNull();
    }

    private sealed class RecordingHandler(HttpResponseMessage response) : HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }

        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Request = request;
            Body = request.Content == null
                ? null
                : await request.Content.ReadAsStringAsync(cancellationToken);
            return response;
        }
    }
}
