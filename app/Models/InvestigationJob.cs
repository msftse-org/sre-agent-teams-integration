using Microsoft.Bot.Schema;

namespace SreAgentTeamsBridge.Models;

public sealed record InvestigationJob(
    string Prompt,
    string UserId,
    string DisplayName,
    ConversationReference ConversationReference,
    bool StartNewThread = false,
    string Source = "Teams",
    string? AlertId = null,
    string? AlertEventKey = null,
    string? Severity = null,
    string? TargetResourceId = null);

public sealed record InvestigationResult(
    string ThreadId,
    string Status,
    string Response,
    IReadOnlyList<string>? Warnings = null);

public sealed record InvestigationProgress(string Text, bool IsWarning = false);