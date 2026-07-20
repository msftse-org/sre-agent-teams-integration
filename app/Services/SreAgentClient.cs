using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Azure.Core;
using Azure.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using SreAgentTeamsBridge.Models;

namespace SreAgentTeamsBridge.Services;

public sealed class SreAgentClient
{
    private static readonly string[] DataPlaneScopes = ["59f0a04a-b322-4310-adc9-39ac41e9631e/.default"];
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private const string FollowUpPrompt =
        "Please proceed with the investigation using all available tools and information. " +
        "Use your best judgment and provide your complete findings including root cause analysis and recommended next steps.";
    private static readonly string[] DirectionPatterns =
    [
        "do you want me to", "would you like me to", "shall i", "should i proceed", "should i continue",
        "do you prefer", "would you prefer", "what would you like me to", "how would you like me to",
        "do you want to proceed", "would you like to proceed"
    ];
    private static readonly string[] ProgressPatterns =
    [
        "i'm checking", "i am checking", "i'll check", "i will check", "let me check",
        "i'm investigating", "i am investigating", "i'll investigate", "i will investigate",
        "i'm looking", "i am looking", "i'll look", "i will look", "will count them"
    ];

    private readonly HttpClient _httpClient;
    private readonly TokenCredential _credential;
    private readonly Uri _endpoint;
    private readonly string _agentName;
    private readonly ILogger<SreAgentClient> _logger;

    public SreAgentClient(HttpClient httpClient, IConfiguration configuration, ILogger<SreAgentClient> logger)
    {
        _httpClient = httpClient;
        _logger = logger;

        var endpoint = configuration["SRE_AGENT_ENDPOINT"]
            ?? throw new InvalidOperationException("SRE_AGENT_ENDPOINT is not configured.");
        _endpoint = new Uri(endpoint.EndsWith('/') ? endpoint : $"{endpoint}/");
        if (_endpoint.Scheme != Uri.UriSchemeHttps ||
            !_endpoint.Host.EndsWith(".azuresre.ai", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("SRE_AGENT_ENDPOINT must be an HTTPS URL under *.azuresre.ai.");
        }

        var resourceId = configuration["SRE_AGENT_RESOURCE_ID"]
            ?? throw new InvalidOperationException("SRE_AGENT_RESOURCE_ID is not configured.");
        _agentName = resourceId.Split('/', StringSplitOptions.RemoveEmptyEntries).Last();

        var clientId = configuration["SRE_AGENT_MI_CLIENT_ID"]
            ?? throw new InvalidOperationException("SRE_AGENT_MI_CLIENT_ID is not configured.");
        _credential = new DefaultAzureCredential(new DefaultAzureCredentialOptions
        {
            ManagedIdentityClientId = clientId
        });
    }

    public async Task<InvestigationResult> RespondAsync(
        string prompt,
        string userId,
        string displayName,
        string? threadId,
        CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        var previousMessageIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (string.IsNullOrWhiteSpace(threadId))
        {
            var thread = await SendAsync<ThreadResponse>(
                HttpMethod.Post,
                "api/v1/threads",
                new
                {
                    startMessage = new
                    {
                        text = prompt,
                        userId,
                        displayName,
                        agent = _agentName
                    }
                },
                timeout.Token);

            threadId = thread?.Id;
            if (string.IsNullOrWhiteSpace(threadId))
            {
                throw new InvalidOperationException("SRE Agent created a thread without returning an ID.");
            }

            _logger.LogInformation("Created SRE Agent thread {ThreadId}", threadId);
        }
        else
        {
            previousMessageIds = (await GetMessagesAsync(threadId, timeout.Token))
                .Where(message => !string.IsNullOrWhiteSpace(message.Id))
                .Select(message => message.Id!)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            await SendAsync<JsonElement>(
                HttpMethod.Post,
                $"api/v1/threads/{Uri.EscapeDataString(threadId)}/messages",
                new
                {
                    text = prompt,
                    userId,
                    displayName,
                    agent = _agentName
                },
                timeout.Token);
            _logger.LogInformation("Continued SRE Agent thread {ThreadId}", threadId);
        }

        for (var followUps = 0; followUps <= 20; followUps++)
        {
            var messages = await PollForStableCompletionAsync(
                threadId,
                previousMessageIds,
                timeout.Token);

            var interactive = messages.LastOrDefault(IsPendingInteractiveRequest);
            if (interactive is not null)
            {
                var text = interactive.Text ?? interactive.UserQuestion?.Question ?? interactive.Approval?.Description;
                return new InvestigationResult(
                    threadId,
                    "needs-input",
                    text ?? "The agent needs additional information or approval before continuing.");
            }

            var final = messages.LastOrDefault(message =>
                !string.Equals(message.Author?.Role, "user", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(message.Text) &&
                (string.IsNullOrWhiteSpace(message.Id) || !previousMessageIds.Contains(message.Id)));
            if (final is null)
            {
                throw new InvalidOperationException("The SRE Agent completed without a response for the current message.");
            }

            if (!IsProgressOrDirection(final.Text) || followUps == 20)
            {
                return new InvestigationResult(threadId, "completed", final.Text!);
            }

            previousMessageIds = messages
                .Where(message => !string.IsNullOrWhiteSpace(message.Id))
                .Select(message => message.Id!)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            await SendAsync<JsonElement>(
                HttpMethod.Post,
                $"api/v1/threads/{Uri.EscapeDataString(threadId)}/messages",
                new
                {
                    text = FollowUpPrompt,
                    userId,
                    displayName,
                    agent = _agentName
                },
                timeout.Token);
            _logger.LogInformation(
                "Continued progress-only response in SRE Agent thread {ThreadId} (iteration {FollowUps})",
                threadId,
                followUps + 1);
        }

        throw new InvalidOperationException("The SRE Agent exceeded the maximum follow-up count.");
    }

    private async Task<List<ThreadMessage>> PollForStableCompletionAsync(
        string threadId,
        HashSet<string> previousMessageIds,
        CancellationToken cancellationToken)
    {
        const int requiredStablePolls = 4;
        var stablePolls = 0;
        string? candidateFingerprint = null;

        while (!cancellationToken.IsCancellationRequested)
        {
            var messages = await GetMessagesAsync(threadId, cancellationToken);
            var current = await SendAsync<ThreadResponse>(
                HttpMethod.Get,
                $"api/v1/threads/{Uri.EscapeDataString(threadId)}",
                null,
                cancellationToken);
            var candidate = messages.LastOrDefault(message =>
                !string.Equals(message.Author?.Role, "user", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(message.Text) &&
                (string.IsNullOrWhiteSpace(message.Id) || !previousMessageIds.Contains(message.Id)));

            if (current?.LastMessage?.IsComplete == true && candidate is not null)
            {
                var fingerprint = $"{candidate.Id}|{candidate.TimeStamp}|{candidate.Text}";
                stablePolls = string.Equals(candidateFingerprint, fingerprint, StringComparison.Ordinal)
                    ? stablePolls + 1
                    : 1;
                candidateFingerprint = fingerprint;
                if (stablePolls >= requiredStablePolls)
                {
                    return messages;
                }
            }
            else
            {
                stablePolls = 0;
                candidateFingerprint = null;
            }

            await Task.Delay(TimeSpan.FromSeconds(3), cancellationToken);
        }

        throw new TimeoutException("The SRE Agent investigation exceeded the 10-minute timeout.");
    }

    private async Task<List<ThreadMessage>> GetMessagesAsync(string threadId, CancellationToken cancellationToken)
    {
        using var document = await SendDocumentAsync(
            HttpMethod.Get,
            $"api/v1/threads/{Uri.EscapeDataString(threadId)}/messages",
            null,
            cancellationToken);
        var root = document.RootElement;
        var messages = root.ValueKind == JsonValueKind.Array
            ? root
            : root.TryGetProperty("value", out var value) ? value : default;
        return messages.ValueKind == JsonValueKind.Array
            ? JsonSerializer.Deserialize<List<ThreadMessage>>(messages.GetRawText(), JsonOptions) ?? []
            : [];
    }

    private async Task<T?> SendAsync<T>(
        HttpMethod method,
        string path,
        object? body,
        CancellationToken cancellationToken)
    {
        using var document = await SendDocumentAsync(method, path, body, cancellationToken);
        return document.RootElement.Deserialize<T>(JsonOptions);
    }

    private async Task<JsonDocument> SendDocumentAsync(
        HttpMethod method,
        string path,
        object? body,
        CancellationToken cancellationToken)
    {
        var token = await _credential.GetTokenAsync(new TokenRequestContext(DataPlaneScopes), cancellationToken);
        using var request = new HttpRequestMessage(method, new Uri(_endpoint, path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (body is not null)
        {
            request.Content = new StringContent(JsonSerializer.Serialize(body, JsonOptions), Encoding.UTF8, "application/json");
        }

        using var response = await _httpClient.SendAsync(request, cancellationToken);
        var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                $"SRE Agent request {method} {path} failed with {(int)response.StatusCode}: {responseBody}");
        }

        return JsonDocument.Parse(string.IsNullOrWhiteSpace(responseBody) ? "{}" : responseBody);
    }

    private static bool IsPendingInteractiveRequest(ThreadMessage message) =>
        string.Equals(message.MessageType, "UserQuestion", StringComparison.OrdinalIgnoreCase) &&
        string.Equals(message.UserQuestion?.Status, "Pending", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(message.MessageType, "Approval", StringComparison.OrdinalIgnoreCase) &&
        (string.Equals(message.Approval?.Status, "Pending", StringComparison.OrdinalIgnoreCase) ||
         string.Equals(message.Approval?.Status, "PendingAuthorization", StringComparison.OrdinalIgnoreCase));

    private static bool IsProgressOrDirection(string? text)
    {
        var normalized = (text ?? string.Empty).ToLowerInvariant().Trim();
        return DirectionPatterns.Any(normalized.Contains) || ProgressPatterns.Any(normalized.Contains);
    }

    private sealed record ThreadResponse(string? Id, ThreadLastMessage? LastMessage);
    private sealed record ThreadLastMessage(bool? IsComplete, MessageAuthor? Author, string? Text);
    private sealed record MessageAuthor(string? Role);
    private sealed record ThreadMessage(
        string? Id,
        string? TimeStamp,
        MessageAuthor? Author,
        string? Text,
        string? MessageType,
        bool? IsComplete,
        Approval? Approval,
        UserQuestion? UserQuestion);
    private sealed record Approval(string? Id, string? Description, string? Status);
    private sealed record UserQuestion(string? Question, string? Status);
}