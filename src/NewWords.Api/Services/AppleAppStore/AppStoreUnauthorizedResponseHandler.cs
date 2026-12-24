using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace NewWords.Api.Services.AppleAppStore;

/// <summary>
/// Keeps the App Store library's error parsing status-aware when Apple returns an empty or
/// malformed HTTP 401 body. Other statuses and valid Apple error objects are left untouched.
/// </summary>
public sealed class AppStoreUnauthorizedResponseHandler : DelegatingHandler
{
    private static readonly byte[] FallbackErrorBody = Encoding.UTF8.GetBytes(
        "{\"errorCode\":401,\"errorMessage\":\"App Store Server API returned HTTP 401.\"}");

    public AppStoreUnauthorizedResponseHandler()
    {
    }

    public AppStoreUnauthorizedResponseHandler(HttpMessageHandler innerHandler)
    {
        InnerHandler = innerHandler;
    }

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var response = await base.SendAsync(request, cancellationToken);
        if (response.StatusCode != HttpStatusCode.Unauthorized)
        {
            return response;
        }

        var body = response.Content == null
            ? []
            : await response.Content.ReadAsByteArrayAsync(cancellationToken);
        if (IsAppleErrorObject(body))
        {
            return response;
        }

        response.Content?.Dispose();
        response.Content = new ByteArrayContent(FallbackErrorBody);
        response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        return response;
    }

    private static bool IsAppleErrorObject(byte[] body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            return root.ValueKind == JsonValueKind.Object
                   && root.TryGetProperty("errorCode", out _)
                   && root.TryGetProperty("errorMessage", out _);
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
