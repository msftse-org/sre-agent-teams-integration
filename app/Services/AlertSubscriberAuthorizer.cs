using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Azure.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace SreAgentTeamsBridge.Services;

public interface IAlertSubscriberAuthorizer
{
    Task<bool> IsAuthorizedAsync(string? aadUserObjectId, CancellationToken cancellationToken);
}

public sealed class AlertSubscriberAuthorizer : IAlertSubscriberAuthorizer
{
    private static readonly string[] GraphScopes = ["https://graph.microsoft.com/.default"];
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly HttpClient _httpClient;
    private readonly TokenCredential _credential;
    private readonly ILogger<AlertSubscriberAuthorizer> _logger;
    private readonly HashSet<string> _authorizedUsers;
    private readonly string[] _authorizedGroups;

    public AlertSubscriberAuthorizer(
        HttpClient httpClient,
        TokenCredential credential,
        IConfiguration configuration,
        ILogger<AlertSubscriberAuthorizer> logger)
    {
        _httpClient = httpClient;
        _credential = credential;
        _logger = logger;
        _authorizedUsers = ParseIds(configuration["ALERT_SUBSCRIBER_AAD_OBJECT_IDS"])
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        _authorizedGroups = ParseIds(configuration["ALERT_SUBSCRIBER_AAD_GROUP_IDS"]);
    }

    public async Task<bool> IsAuthorizedAsync(
        string? aadUserObjectId,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(aadUserObjectId))
        {
            return false;
        }

        if (_authorizedUsers.Contains(aadUserObjectId))
        {
            return true;
        }

        if (_authorizedGroups.Length == 0)
        {
            return false;
        }

        try
        {
            var token = await _credential.GetTokenAsync(
                new TokenRequestContext(GraphScopes),
                cancellationToken);
            foreach (var groupIds in _authorizedGroups.Chunk(20))
            {
                using var request = new HttpRequestMessage(
                    HttpMethod.Post,
                    $"https://graph.microsoft.com/v1.0/users/{Uri.EscapeDataString(aadUserObjectId)}/checkMemberGroups");
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
                request.Content = JsonContent.Create(new { groupIds });

                using var response = await _httpClient.SendAsync(request, cancellationToken);
                if (!response.IsSuccessStatusCode)
                {
                    _logger.LogWarning(
                        "Microsoft Graph membership check failed with status {StatusCode}",
                        (int)response.StatusCode);
                    return false;
                }

                var result = await response.Content.ReadFromJsonAsync<MembershipResponse>(
                    JsonOptions,
                    cancellationToken);
                if (result?.Value is { Length: > 0 })
                {
                    return true;
                }
            }

            return false;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Microsoft Graph membership check failed");
            return false;
        }
    }

    private static string[] ParseIds(string? value) =>
        (value ?? string.Empty)
            .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    private sealed record MembershipResponse(string[] Value);
}