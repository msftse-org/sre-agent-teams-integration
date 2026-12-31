using Azure.Core;
using Azure.Data.Tables;
using Azure.Identity;
using Microsoft.Extensions.Configuration;

namespace SreAgentTeamsBridge.Services;

public static class StorageClients
{
    public static TokenCredential Credential(IConfiguration configuration) =>
        new ManagedIdentityCredential(ManagedIdentityId.FromUserAssignedClientId(
            configuration["BRIDGE_STORAGE_MI_CLIENT_ID"]
                ?? throw new InvalidOperationException("BRIDGE_STORAGE_MI_CLIENT_ID is not configured.")));

    public static TableClient Table(IConfiguration configuration, string name) =>
        configuration["AzureWebJobsStorage:tableServiceUri"] is { Length: > 0 } endpoint
            ? new TableClient(new Uri(endpoint), name, Credential(configuration))
            : new TableClient(configuration["AzureWebJobsStorage"]
                ?? throw new InvalidOperationException("Storage is not configured."), name);
}
