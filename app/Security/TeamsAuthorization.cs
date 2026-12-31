using Microsoft.Agents.Core.Models;
using Microsoft.Agents.Core.Serialization;
using SreAgentTeamsBridge.Models;

namespace SreAgentTeamsBridge.Security;

public sealed record TeamsCaller(string TenantId, string UserId);

public sealed class TeamsAuthorization(BridgeOptions options)
{
    public TeamsCaller? Authorize(IActivity activity)
    {
        if (!string.Equals(activity.ChannelId?.ToString(), "msteams", StringComparison.Ordinal) ||
            string.IsNullOrWhiteSpace(activity.Id) ||
            string.IsNullOrWhiteSpace(activity.Conversation?.Id) ||
            string.IsNullOrWhiteSpace(activity.From?.Id) ||
            !IsBotRecipient(activity.Recipient?.Id) ||
            !IsTeamsServiceUrl(activity.ServiceUrl) ||
            (options.CrossTenant && activity.Conversation?.ConversationType != "personal"))
            return null;

        var tenant = activity.Conversation?.TenantId;
        string? channelTenant = null;
        if (activity.ChannelData is not null)
        {
            var data = ProtocolJsonSerializer.ToJsonElement(activity.ChannelData);
            if (data.ValueKind == System.Text.Json.JsonValueKind.Object &&
                data.TryGetProperty("tenant", out var channelDataTenant) &&
                channelDataTenant.ValueKind == System.Text.Json.JsonValueKind.Object &&
                channelDataTenant.TryGetProperty("id", out var id) &&
                id.ValueKind == System.Text.Json.JsonValueKind.String)
                channelTenant = id.GetString();
        }
        if (!string.IsNullOrWhiteSpace(tenant) && !string.IsNullOrWhiteSpace(channelTenant) &&
            !string.Equals(tenant, channelTenant, StringComparison.OrdinalIgnoreCase))
            return null;
        tenant = string.IsNullOrWhiteSpace(tenant) ? channelTenant : tenant;
        if (!Guid.TryParseExact(tenant, "D", out var tenantId) || tenantId == Guid.Empty ||
            !Guid.TryParseExact(activity.From?.AadObjectId, "D", out var userId) || userId == Guid.Empty ||
            !options.IsAllowed(tenantId.ToString(), userId.ToString()))
            return null;
        // Persist explicit tenant context even when Teams supplied it only in channelData.
        activity.Conversation!.TenantId = tenantId.ToString();
        return new TeamsCaller(tenantId.ToString(), userId.ToString());
    }

    public bool Authorize(InvestigationJob job)
    {
        var reference = job.ConversationReference;
        return reference is not null && job.Prompt is { Length: > 0 and <= 4000 } &&
            job.SchemaVersion == 1 && job.BotAppId == options.AppId &&
            job.Operation == (options.Echo ? "echo" : "sre") &&
            !string.IsNullOrWhiteSpace(job.ActivityId) &&
            job.ActivityId == reference.ActivityId &&
            job.CorrelationId == JobIdentity.Create(job.TenantId, job.UserId, job.BotAppId,
                reference.Conversation?.Id ?? "", job.ActivityId) &&
            options.IsAllowed(job.TenantId, job.UserId) &&
            string.Equals(job.TenantId, reference.Conversation?.TenantId, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(job.UserId, reference.User?.AadObjectId, StringComparison.OrdinalIgnoreCase) &&
            reference.ChannelId?.ToString() == "msteams" && IsBotRecipient(reference.Agent?.Id) &&
            !string.IsNullOrWhiteSpace(reference.User?.Id) &&
            !string.IsNullOrWhiteSpace(reference.Conversation?.Id) &&
            IsTeamsServiceUrl(reference.ServiceUrl) &&
            (!options.CrossTenant || reference.Conversation?.ConversationType == "personal");
    }

    private bool IsBotRecipient(string? id) =>
        string.Equals(id, options.AppId, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(id, $"28:{options.AppId}", StringComparison.OrdinalIgnoreCase);

    // Public-cloud Teams only. Avoid a wildcard credential destination and private/loopback URLs.
    public static bool IsTeamsServiceUrl(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == "https" &&
        uri.IsDefaultPort && string.IsNullOrEmpty(uri.UserInfo) &&
        string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment) &&
        (uri.Host.Equals("smba.trafficmanager.net", StringComparison.OrdinalIgnoreCase) ||
         uri.Host.Equals("smba.infra.teams.microsoft.com", StringComparison.OrdinalIgnoreCase));
}
