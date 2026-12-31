using Microsoft.Agents.Core.Models;

namespace SreAgentTeamsBridge.Models;

public sealed record InvestigationJob(
    string Prompt,
    string UserId,
    string DisplayName,
    ConversationReference ConversationReference,
    bool StartNewThread = false,
    string TenantId = "",
    string BotAppId = "",
    string ActivityId = "",
    string CorrelationId = "",
    string Operation = "sre",
    int SchemaVersion = 1);

public sealed record InvestigationResult(
    string ThreadId,
    string Status,
    string Response,
    IReadOnlyList<string>? Warnings = null);

public sealed record InvestigationProgress(string Text, bool IsWarning = false);