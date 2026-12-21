namespace PosApi;

/// <summary>Settings read from environment variables (docker-compose.yml passes them from .env).</summary>
public record Settings(string ConnectionString, string KeyPath, string[] CorsOrigins)
{
    public static Settings FromEnvironment()
    {
        static string Get(string name) => Environment.GetEnvironmentVariable(name)?.Trim() ?? "";

        var connectionString = Get("CONNECTION_STRING");
        if (connectionString.Length == 0)
            throw new InvalidOperationException("CONNECTION_STRING is not set (cp .env.template .env, then docker compose up).");

        return new Settings(
            connectionString,
            Get("JWT_KEY_PATH") is { Length: > 0 } path ? path : "keys/jwt-signing.pem",
            Get("CORS_ORIGINS").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }
}
