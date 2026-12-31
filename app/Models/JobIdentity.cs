using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SreAgentTeamsBridge.Models;

public static class JobIdentity
{
    public static string Create(params string[] parts) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(parts))))
            .ToLowerInvariant();
}
