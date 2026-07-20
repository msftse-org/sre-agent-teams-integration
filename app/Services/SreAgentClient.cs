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
        Func<InvestigationProgress, Task>? reportProgress,
        CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        var previousMessageIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var reportedMessages = new HashSet<string>(StringComparer.Ordinal);
        var warnings = new List<string>();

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
            previousMessageIds = (await GetMessagesPageAsync(threadId, timeout.Token)).Messages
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
                reportedMessages,
                warnings,
                reportProgress,
                timeout.Token);

            var interactive = messages.LastOrDefault(IsPendingInteractiveRequest);
            if (interactive is not null)
            {
                var text = interactive.Text ?? interactive.UserQuestion?.Question ?? interactive.Approval?.Description;
                return new InvestigationResult(
                    threadId,
                    "needs-input",
                    text ?? "The agent needs additional information or approval before continuing.",
                    warnings);
            }

            var final = messages.LastOrDefault(message =>
                IsCompletedResponse(message) &&
                (string.IsNullOrWhiteSpace(message.Id) || !previousMessageIds.Contains(message.Id)));
            if (final is null)
            {
                throw new InvalidOperationException("The SRE Agent completed without a response for the current message.");
            }

            if (!IsProgressOrDirection(final.Text) || followUps == 20)
            {
                return new InvestigationResult(threadId, "completed", final.Text!, warnings);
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
        HashSet<string> reportedMessages,
        List<string> warnings,
        Func<InvestigationProgress, Task>? reportProgress,
        CancellationToken cancellationToken)
    {
        const int requiredStablePolls = 4;
        var stablePolls = 0;
        string? candidateFingerprint = null;

        while (!cancellationToken.IsCancellationRequested)
        {
            var page = await GetMessagesPageAsync(threadId, cancellationToken);
            var messages = page.Messages;
            try
            {
                await ReportNewEventsAsync(
                    messages,
                    previousMessageIds,
                    reportedMessages,
                    warnings,
                    reportProgress);
            }
            catch (Exception exception)
            {
                _logger.LogWarning(
                    exception,
                    "Unable to parse SRE progress events for thread {ThreadId}; investigation polling will continue",
                    threadId);
            }
            var candidate = messages.LastOrDefault(message =>
                IsCompletedResponse(message) &&
                (string.IsNullOrWhiteSpace(message.Id) || !previousMessageIds.Contains(message.Id)));

            if (string.Equals(page.State, "Idle", StringComparison.OrdinalIgnoreCase) && candidate is not null)
            {
                var fingerprint = string.Join('|', messages
                    .Where(message => string.IsNullOrWhiteSpace(message.Id) || !previousMessageIds.Contains(message.Id))
                    .Select(CreateMessageKey));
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

    private static async Task ReportNewEventsAsync(
        IEnumerable<ThreadMessage> messages,
        HashSet<string> previousMessageIds,
        HashSet<string> reportedMessages,
        List<string> warnings,
        Func<InvestigationProgress, Task>? reportProgress)
    {
        foreach (var message in messages.Where(message =>
                     string.IsNullOrWhiteSpace(message.Id) || !previousMessageIds.Contains(message.Id)))
        {
            if (string.Equals(message.MessageType, "Reasoning", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var key = CreateMessageKey(message);
            if (!reportedMessages.Add(key))
            {
                continue;
            }

            var toolIssue = ExtractToolIssue(message);
            if (!string.IsNullOrWhiteSpace(toolIssue))
            {
                var isNewWarning = !warnings.Contains(toolIssue, StringComparer.OrdinalIgnoreCase);
                if (isNewWarning)
                {
                    warnings.Add(toolIssue);
                }
                if (isNewWarning && reportProgress is not null)
                {
                    await reportProgress(new InvestigationProgress(toolIssue, true));
                }
                continue;
            }

            var progressText = ExtractToolProgress(message) ?? message.Text;
            if (reportProgress is not null &&
                !string.IsNullOrWhiteSpace(progressText) &&
                (message.IsComplete != true || IsProgressOrDirection(progressText)))
            {
                await reportProgress(new InvestigationProgress(progressText));
            }
        }
    }

    private static string? ExtractToolProgress(ThreadMessage message)
    {
        var messageType = message.MessageType ?? string.Empty;
        var isToolEvent = messageType.Contains("tool", StringComparison.OrdinalIgnoreCase) ||
            messageType.Contains("action", StringComparison.OrdinalIgnoreCase) ||
            messageType.Contains("command", StringComparison.OrdinalIgnoreCase);
        var title = FindStringValue(message.RawData, ["description"]) ??
            FindStringValue(message.RawData, ["title", "name", "toolName", "command"]);
        if (!isToolEvent && string.IsNullOrWhiteSpace(title))
        {
            return null;
        }

        var status = FindStringValue(message.RawData, ["status", "state"]);
        return (title, status) switch
        {
            ({ Length: > 0 }, { Length: > 0 }) => $"{title} ({status})",
            ({ Length: > 0 }, _) => title,
            _ => message.Text
        };
    }

    private static string? ExtractToolIssue(ThreadMessage message)
    {
        var status = FindStringValue(message.RawData, ["status", "state"]);
        var detail = FindStringValue(message.RawData, ["error", "errorMessage", "failure", "failureReason"]);
        var output = FindStringValue(message.RawData, ["output"]);
        var requiredScopes = FindStringValue(message.RawData, ["requiredScopes"]);
        var clusterResourceId = FindStringValue(message.RawData, ["clusterResourceId"]);
        if (!string.IsNullOrWhiteSpace(requiredScopes) &&
            (string.Equals(status, "Cancelled", StringComparison.OrdinalIgnoreCase) ||
             ContainsAuthorizationFailure(output)))
        {
            var clusterName = clusterResourceId?.Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
            var target = string.IsNullOrWhiteSpace(clusterName) ? "the AKS cluster" : $"AKS cluster {clusterName}";
            return $"Permission required for {target}: the SRE Agent managed identity could not retrieve " +
                $"the cluster credentials ({output ?? status}). Required scopes: {requiredScopes}.";
        }

        var normalized = $"{status} {detail} {message.Text}".ToLowerInvariant();
        var isIssue = IsFailureStatus(status) || !string.IsNullOrWhiteSpace(detail) ||
            normalized.Contains(" failed") || normalized.Contains("failure") ||
            normalized.Contains("forbidden") || normalized.Contains("unauthorized") ||
            normalized.Contains("permission denied") || normalized.Contains("network error") ||
            normalized.Contains("timed out") || normalized.Contains("timeout");
        if (!isIssue)
        {
            return null;
        }

        var title = FindStringValue(message.RawData, ["description"]) ??
            FindStringValue(message.RawData, ["title", "name", "toolName", "command"]);
        var text = detail ?? message.Text ?? status ?? "The SRE Agent reported a tool failure.";
        return string.IsNullOrWhiteSpace(title) ? text : $"{title}: {text}";
    }

    private static bool ContainsAuthorizationFailure(string? value) =>
        value is not null &&
        (value.Contains("forbidden", StringComparison.OrdinalIgnoreCase) ||
         value.Contains("unauthorized", StringComparison.OrdinalIgnoreCase) ||
         value.Contains("authorization", StringComparison.OrdinalIgnoreCase) ||
         value.Contains("permission denied", StringComparison.OrdinalIgnoreCase));

    private static bool IsFailureStatus(string? status) =>
        status is not null && new[]
        {
            "error", "failed", "failure", "forbidden", "unauthorized", "denied", "timedout", "timeout"
        }.Any(value => status.Equals(value, StringComparison.OrdinalIgnoreCase));

    private static string CreateMessageKey(ThreadMessage message)
    {
        string rawData;
        try
        {
            rawData = message.RawData.GetRawText();
        }
        catch
        {
            rawData = string.Empty;
        }

        return $"{message.Id}|{message.TimeStamp}|{message.MessageType}|{message.Text}|{rawData}";
    }

    private static string? FindStringValue(JsonElement element, IReadOnlyCollection<string> names)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (names.Contains(property.Name, StringComparer.OrdinalIgnoreCase) &&
                    property.Value.ValueKind == JsonValueKind.String &&
                    !string.IsNullOrWhiteSpace(property.Value.GetString()))
                {
                    return property.Value.GetString();
                }

                var nested = FindStringValue(property.Value, names);
                if (!string.IsNullOrWhiteSpace(nested))
                {
                    return nested;
                }
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                var nested = FindStringValue(item, names);
                if (!string.IsNullOrWhiteSpace(nested))
                {
                    return nested;
                }
            }
        }

        return null;
    }

    private async Task<MessagesPage> GetMessagesPageAsync(string threadId, CancellationToken cancellationToken)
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
        var items = messages.ValueKind == JsonValueKind.Array
            ? JsonSerializer.Deserialize<List<ThreadMessage>>(messages.GetRawText(), JsonOptions) ?? []
            : [];
        var state = root.ValueKind == JsonValueKind.Object &&
            root.TryGetProperty("state", out var stateElement) &&
            stateElement.ValueKind == JsonValueKind.String
                ? stateElement.GetString()
                : null;
        return new MessagesPage(items, state);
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

    private static bool IsCompletedResponse(ThreadMessage message)
    {
        var messageType = message.MessageType ?? string.Empty;
        var isToolEvent = messageType.Contains("tool", StringComparison.OrdinalIgnoreCase) ||
            messageType.Contains("action", StringComparison.OrdinalIgnoreCase) ||
            messageType.Contains("command", StringComparison.OrdinalIgnoreCase);
        return message.IsComplete == true &&
            !isToolEvent &&
            !string.Equals(messageType, "Reasoning", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(message.Author?.Role, "user", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(message.Text);
    }

    private static bool IsProgressOrDirection(string? text)
    {
        var normalized = (text ?? string.Empty)
            .Replace('\u2018', '\'')
            .Replace('\u2019', '\'')
            .ToLowerInvariant()
            .Trim();
        return DirectionPatterns.Any(normalized.Contains) || ProgressPatterns.Any(normalized.Contains);
    }

    private sealed record ThreadResponse(string? Id, ThreadLastMessage? LastMessage);
    private sealed record ThreadLastMessage(bool? IsComplete, MessageAuthor? Author, string? Text);
    private sealed record MessagesPage(List<ThreadMessage> Messages, string? State);
    private sealed record MessageAuthor(string? Role);
    private sealed record ThreadMessage(
        string? Id,
        string? TimeStamp,
        MessageAuthor? Author,
        string? Text,
        string? MessageType,
        bool? IsComplete,
        Approval? Approval,
        UserQuestion? UserQuestion)
    {
        [System.Text.Json.Serialization.JsonExtensionData]
        public Dictionary<string, JsonElement>? AdditionalData { get; init; }

        public JsonElement RawData => JsonSerializer.SerializeToElement(AdditionalData ?? [], JsonOptions);
    }
    private sealed record Approval(string? Id, string? Description, string? Status);
    private sealed record UserQuestion(string? Question, string? Status);
}