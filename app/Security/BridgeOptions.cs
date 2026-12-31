using Microsoft.Extensions.Configuration;

namespace SreAgentTeamsBridge.Security;

public sealed class BridgeOptions
{
    public string AppId { get; }
    public string BotTenantId { get; }
    public bool CrossTenant { get; }
    public bool Echo { get; }
    public IReadOnlySet<string> AllowedTenants { get; }
    public IReadOnlySet<string> AllowedUsers { get; }

    public BridgeOptions(IConfiguration configuration)
    {
        AppId = RequiredGuid(configuration["MicrosoftAppId"], "MicrosoftAppId");
        BotTenantId = RequiredGuid(configuration["MicrosoftAppTenantId"], "MicrosoftAppTenantId");
        var mode = configuration["BRIDGE_DEPLOYMENT_MODE"] ?? "same_tenant";
        var backend = configuration["BRIDGE_BACKEND"] ?? "sre";
        if (mode is not ("same_tenant" or "cross_tenant") || backend is not ("echo" or "sre"))
            throw new InvalidOperationException("Invalid bridge deployment mode or backend.");
        CrossTenant = mode == "cross_tenant";
        Echo = backend == "echo";
        // Cross-tenant SRE is deliberately gated on completion of the live messaging milestone.
        if (CrossTenant && !Echo)
            throw new InvalidOperationException("Cross-tenant mode currently supports only the echo backend.");

        AllowedTenants = ReadIds(configuration["TEAMS_ALLOWED_TENANT_IDS"] ??
            (CrossTenant ? "" : BotTenantId));
        if (AllowedTenants.Count == 0)
            throw new InvalidOperationException("At least one allowed Teams tenant is required.");
        if (!CrossTenant && (AllowedTenants.Count != 1 || !AllowedTenants.Contains(BotTenantId)))
            throw new InvalidOperationException("Same-tenant mode accepts only the bot identity tenant.");
        // Entries are tenant GUID:user object GUID. Empty denies everyone in cross-tenant mode.
        var users = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in (configuration["TEAMS_ALLOWED_USERS"] ?? "")
                     .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = pair.Split(':');
            if (parts.Length != 2)
                throw new InvalidOperationException("TEAMS_ALLOWED_USERS must contain tenantId:userObjectId pairs.");
            var tenant = RequiredGuid(parts[0], "allowed user tenant");
            if (!AllowedTenants.Contains(tenant))
                throw new InvalidOperationException("Allowed user tenant is not in the tenant allowlist.");
            users.Add($"{tenant}:{RequiredGuid(parts[1], "allowed user object ID")}");
        }
        AllowedUsers = users;
    }

    public bool IsAllowed(string tenant, string user) =>
        AllowedTenants.Contains(tenant) &&
        (AllowedUsers.Contains($"{tenant}:{user}") || (!CrossTenant && AllowedUsers.Count == 0));

    private static HashSet<string> ReadIds(string value) => value
        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(id => RequiredGuid(id, "allowed tenant ID"))
        .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static string RequiredGuid(string? value, string name) =>
        Guid.TryParseExact(value, "D", out var id) && id != Guid.Empty
            ? id.ToString("D")
            : throw new InvalidOperationException($"{name} must be a nonempty GUID.");
}
