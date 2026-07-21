using Azure.Core;
using Azure.Identity;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Bot.Builder;
using Microsoft.Bot.Builder.Integration.AspNet.Core;
using Microsoft.Bot.Connector.Authentication;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SreAgentTeamsBridge.Bot;
using SreAgentTeamsBridge.Services;

var host = new HostBuilder()
    .ConfigureFunctionsWebApplication()
    .ConfigureServices(services =>
    {
        services.AddApplicationInsightsTelemetryWorkerService();
        services.ConfigureFunctionsApplicationInsights();
        services.AddHttpClient<SreAgentClient>();
        services.AddSingleton<TokenCredential>(provider =>
        {
            var configuration = provider.GetRequiredService<IConfiguration>();
            return new DefaultAzureCredential(new DefaultAzureCredentialOptions
            {
                ManagedIdentityClientId = configuration["SRE_AGENT_MI_CLIENT_ID"]
            });
        });
        services.AddHttpClient<IAlertSubscriberAuthorizer, AlertSubscriberAuthorizer>();
        services.AddSingleton<ITeamsUserIdentityResolver, TeamsUserIdentityResolver>();

        services.AddSingleton<BotFrameworkAuthentication, ConfigurationBotFrameworkAuthentication>();
        services.AddSingleton<CloudAdapter, AdapterWithErrorHandler>();
        services.AddSingleton<IBotFrameworkHttpAdapter>(provider => provider.GetRequiredService<CloudAdapter>());
        services.AddTransient<IBot, SreAgentBot>();

        services.AddSingleton<InvestigationQueue>();
        services.AddSingleton<IInvestigationQueue>(provider => provider.GetRequiredService<InvestigationQueue>());
        services.AddSingleton<ThreadMapStore>();
        services.AddSingleton<AlertIncidentStore>();
        services.AddSingleton<IAlertIncidentStore>(provider => provider.GetRequiredService<AlertIncidentStore>());
        services.AddSingleton<IInvestigationConcurrencyGate>(provider => provider.GetRequiredService<AlertIncidentStore>());
        services.AddSingleton<AlertDestinationStore>();
        services.AddSingleton<IAlertDestinationStore>(provider => provider.GetRequiredService<AlertDestinationStore>());
        services.AddSingleton<ITeamsAlertNotifier, TeamsAlertNotifier>();
        services.AddSingleton(provider => AlertOptions.FromConfiguration(provider.GetRequiredService<IConfiguration>()));
        services.AddSingleton<AlertOrchestrator>();
    })
    .Build();

host.Run();