using Ecom.Application.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Ecom.Application.Payments;

public sealed class SadadTokenProvider(
    IHttpClientFactory httpClientFactory,
    IConfiguration configuration,
    ILogger<SadadTokenProvider> logger) : ISadadTokenProvider
{
    private sealed class RefreshEnvelope
    {
        public bool isValid { get; set; }
        public string? errorKey { get; set; }
        public RefreshData? response { get; set; }
    }

    private sealed class RefreshData
    {
        public string refreshToken { get; set; } = string.Empty;
    }

    private sealed class AccessEnvelope
    {
        public bool isValid { get; set; }
        public string? errorKey { get; set; }
        public AccessData? response { get; set; }
    }

    private sealed class AccessData
    {
        public string accessToken { get; set; } = string.Empty;
        public int expiredAfterSeconds { get; set; }
    }

    public async Task<TokenResponse> GenerateTokensAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var (clientKey, clientSecret) = ReadCredentials();

        var httpClient = httpClientFactory.CreateClient("Sadad");
        var refreshToken = await GenerateRefreshTokenAsync(httpClient, clientKey, clientSecret, cancellationToken);
        return await GenerateAccessTokenAsync(httpClient, refreshToken, cancellationToken);
    }

    /// <summary>Prefers the Sadad section, while preserving existing flat environment settings.</summary>
    private (string ClientKey, string ClientSecret) ReadCredentials()
    {
        var clientKey = configuration["Sadad:ClientKey"];
        var clientSecret = configuration["Sadad:ClientSecret"];
        if (clientKey == null && clientSecret == null)
        {
            clientKey = configuration["ClientKey"] ?? Environment.GetEnvironmentVariable("ClientKey");
            clientSecret = configuration["ClientSecret"] ?? Environment.GetEnvironmentVariable("ClientSecret");
        }

        if (string.IsNullOrWhiteSpace(clientKey) || string.IsNullOrWhiteSpace(clientSecret))
            throw AuthenticationFailure("SADAD_CREDENTIALS_MISSING");

        return (clientKey, clientSecret);
    }

    private async Task<string> GenerateRefreshTokenAsync(
        HttpClient httpClient,
        string clientKey,
        string clientSecret,
        CancellationToken cancellationToken)
    {
        var authValue = Convert.ToBase64String(Encoding.ASCII.GetBytes($"{clientKey}:{clientSecret}"));

        using var request = new HttpRequestMessage(HttpMethod.Post, "api/User/GenerateRefreshToken");
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", authValue);

        var envelope = await SendAsync<RefreshEnvelope>(httpClient, request, "REFRESH", cancellationToken);
        if (envelope == null || !envelope.isValid || envelope.response == null)
            throw AuthenticationFailure("SADAD_REFRESH_REJECTED");

        var refreshToken = envelope.response.refreshToken;
        if (string.IsNullOrWhiteSpace(refreshToken))
            throw AuthenticationFailure("SADAD_REFRESH_TOKEN_EMPTY");

        return refreshToken;
    }

    private async Task<TokenResponse> GenerateAccessTokenAsync(
        HttpClient httpClient,
        string refreshToken,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage
        {
            Method = HttpMethod.Post,
            RequestUri = new Uri("api/User/GenerateAccessToken", UriKind.Relative),
            Headers =
            {
                { "accept", "application/json" },
                { "authorization", $"Bearer {refreshToken}" },
            },
        };
        request.Content = new StringContent(
            JsonSerializer.Serialize(new { refreshToken }),
            Encoding.UTF8,
            "application/json");

        var envelope = await SendAsync<AccessEnvelope>(httpClient, request, "ACCESS", cancellationToken);
        if (envelope == null || !envelope.isValid || envelope.response == null)
            throw AuthenticationFailure("SADAD_ACCESS_REJECTED");

        if (string.IsNullOrWhiteSpace(envelope.response.accessToken))
            throw AuthenticationFailure("SADAD_ACCESS_TOKEN_EMPTY");

        return new TokenResponse
        {
            AccessToken = envelope.response.accessToken,
            RefreshToken = refreshToken,
            ExpiredAfterSeconds = envelope.response.expiredAfterSeconds
        };
    }

    private async Task<T?> SendAsync<T>(HttpClient client, HttpRequestMessage request, string stage, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await client.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
                throw AuthenticationFailure($"SADAD_{stage}_HTTP_{(int)response.StatusCode}");

            return JsonSerializer.Deserialize<T>(await response.Content.ReadAsStringAsync(cancellationToken));
        }
        catch (JsonException)
        {
            throw AuthenticationFailure($"SADAD_{stage}_INVALID_RESPONSE");
        }
        catch (HttpRequestException)
        {
            throw AuthenticationFailure($"SADAD_{stage}_NETWORK_ERROR");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw AuthenticationFailure($"SADAD_{stage}_TIMEOUT");
        }
    }

    private InvalidOperationException AuthenticationFailure(string reasonCode)
    {
        // Only fixed diagnostic codes go to monitoring; never log credentials or token responses.
        logger.LogWarning("Sadad authentication failed. ReasonCode={ReasonCode}", reasonCode);
        return new InvalidOperationException($"Payment gateway authentication failed ({reasonCode}).");
    }
}
