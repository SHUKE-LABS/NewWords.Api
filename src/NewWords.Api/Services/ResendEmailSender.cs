using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Extensions.Options;
using NewWords.Api.Exceptions;
using NewWords.Api.Models;
using NewWords.Api.Services.interfaces;

namespace NewWords.Api.Services;

/// <summary>
/// Sends transactional mail through the Resend HTTP API without persisting provider secrets.
/// </summary>
public class ResendEmailSender(
    HttpClient httpClient,
    IOptions<EmailVerificationOptions> options) : IEmailSender
{
    private const string Endpoint = "https://api.resend.com/emails";
    private readonly EmailVerificationOptions _options = options.Value;

    public async Task SendAsync(
        string recipient,
        string subject,
        string htmlBody,
        string textBody,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(_options.ApiKey) ||
            string.IsNullOrWhiteSpace(_options.FromAddress))
        {
            throw new BusinessException(
                "Email verification is not configured. Set EmailVerification:ApiKey and FromAddress.");
        }

        var from = string.IsNullOrWhiteSpace(_options.FromName)
            ? _options.FromAddress
            : $"{_options.FromName} <{_options.FromAddress}>";

        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.ApiKey);
        request.Content = JsonContent.Create(new
        {
            from,
            to = new[] { recipient },
            subject,
            html = htmlBody,
            text = textBody,
        });

        using var response = await httpClient.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new BusinessException("Could not send verification email. Please try again later.");
        }
    }
}
