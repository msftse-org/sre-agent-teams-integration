using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using System.Text.Json;

namespace SreAgentTeamsBridge.Security;

public static class BotAuthentication
{
    public const string Issuer = "https://api.botframework.com";
    public const string Metadata = "https://login.botframework.com/v1/.well-known/openidconfiguration";

    // Uses ASP.NET JWT bearer validation, as in the Agents SDK authentication sample.
    // Only the public-cloud Bot Connector issuer is accepted: no direct user/agent tokens.
    public static void AddBotAuthentication(this IServiceCollection services, BridgeOptions bridge)
    {
        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
        {
            options.MetadataAddress = Metadata;
            options.RequireHttpsMetadata = true;
            options.MapInboundClaims = false;
            options.SaveToken = false;
            options.IncludeErrorDetails = false;
            options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidIssuer = Issuer,
                ValidateAudience = true,
                ValidAudience = bridge.AppId,
                ValidateIssuerSigningKey = true,
                RequireSignedTokens = true,
                RequireExpirationTime = true,
                ValidateLifetime = true,
                ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
                ClockSkew = TimeSpan.FromMinutes(5)
            };
            options.Events = new JwtBearerEvents
            {
                OnTokenValidated = async context =>
                {
                    // Bind this Teams-only endpoint to signing keys endorsed for the
                    // Teams channel, rather than accepting another channel's key.
                    var metadata = context.Options.Configuration ??
                        await context.Options.ConfigurationManager!.GetConfigurationAsync(context.HttpContext.RequestAborted);
                    var key = metadata.JsonWebKeySet?.Keys.FirstOrDefault(key => key.Kid == context.SecurityToken.SigningKey?.KeyId);
                    if (key is null || !key.AdditionalData.TryGetValue("endorsements", out var value) ||
                        JsonSerializer.SerializeToElement(value) is not { ValueKind: JsonValueKind.Array } endorsements ||
                        !endorsements.EnumerateArray().Any(item => item.ValueKind == JsonValueKind.String && item.GetString() == "msteams"))
                        context.Fail("Signing key is not endorsed for Teams.");
                }
            };
        });
    }
}
