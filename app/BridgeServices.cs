using Microsoft.Agents.Authentication;
using Microsoft.Agents.Authentication.Msal;
using Microsoft.Agents.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SreAgentTeamsBridge.Bot;
using SreAgentTeamsBridge.Security;
using SreAgentTeamsBridge.Services;

namespace SreAgentTeamsBridge;

public static class BridgeServices
{
    public static IServiceCollection AddBridge(this IServiceCollection services, IConfiguration configuration)
    {
        var options = new BridgeOptions(configuration);
        var defaults = new Dictionary<string, string?>
        {
            ["Connections:ServiceConnection:Assembly"] = "Microsoft.Agents.Authentication.Msal",
            ["Connections:ServiceConnection:Type"] = "Microsoft.Agents.Authentication.Msal.MsalAuth",
            ["Connections:ServiceConnection:Settings:AuthType"] = options.CrossTenant ? "FederatedCredentials" : "UserManagedIdentity",
            ["Connections:ServiceConnection:Settings:ClientId"] = options.AppId,
            ["Connections:ServiceConnection:Settings:AuthorityEndpoint"] = $"https://login.microsoftonline.com/{options.BotTenantId}",
            ["Connections:ServiceConnection:Settings:Scopes:0"] = "https://api.botframework.com/.default",
            ["ConnectionsMap:0:ServiceUrl"] = "*",
            ["ConnectionsMap:0:Connection"] = "ServiceConnection"
        };
        defaults["MSALConfiguration:MSALEnabledLogPII"] = "false";
        if (options.CrossTenant)
        {
            var identity = configuration["BOT_FEDERATED_MI_CLIENT_ID"];
            if (!Guid.TryParse(identity, out var id) || id == Guid.Empty)
                throw new InvalidOperationException("BOT_FEDERATED_MI_CLIENT_ID must be configured for federation.");
            defaults["Connections:ServiceConnection:Settings:FederatedClientId"] = identity;
        }
        // Preserve old MI settings while explicitly configuring the new SDK.
        // Credential type and app identity cannot be overridden by ambient connection settings.
        var sdkConfiguration = new ConfigurationBuilder().AddConfiguration(configuration)
            .AddInMemoryCollection(defaults).Build();
        services.AddSingleton(options);
        services.AddLogging(logging => logging.AddConfiguration(configuration.GetSection("Logging")));
        services.AddSingleton<TeamsAuthorization>();
        services.AddBotAuthentication(options);
        services.AddHttpClient();
        services.AddDefaultMsalAuth(sdkConfiguration);
        services.AddSingleton<IConnections>(sp => new ConfigurationConnections(sp, sdkConfiguration));
        services.AddSingleton<IChannelServiceClientFactory>(sp => new RestChannelServiceClientFactory(
            sdkConfiguration, sp.GetRequiredService<IHttpClientFactory>(), sp.GetRequiredService<IConnections>()));
        services.AddSingleton<AdapterWithErrorHandler>();
        services.AddTransient<IAgent, SreAgentBot>();
        services.AddSingleton<IInvestigationQueue, InvestigationQueue>();
        services.AddSingleton<IProactiveMessenger, ProactiveMessenger>();
        services.AddSingleton<IReplyReceiptStore, ReplyReceiptStore>();
        if (!options.Echo)
        {
            services.AddHttpClient<SreAgentClient>();
            services.AddSingleton<ThreadMapStore>();
        }
        return services;
    }
}
