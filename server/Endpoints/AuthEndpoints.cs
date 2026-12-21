using PosApi.Auth;

namespace PosApi.Endpoints;

public static class AuthEndpoints
{
    public const int MaxTerminalIdLength = 64;

    public static void MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        // DEMO ONLY: this stands in for real terminal enrollment. A terminal makes up its ID and we issue
        // a token for it without asking any questions. A real app would only issue tokens to enrolled
        // terminals or signed-in staff (e.g. through an identity provider).
        app.MapPost("/api/auth/token", (TokenRequest request, TokenService tokens) =>
        {
            var terminalId = request.TerminalId?.Trim();
            if (string.IsNullOrEmpty(terminalId))
                return ApiResults.Error(400, "terminal_id is required.");
            if (terminalId.Length > MaxTerminalIdLength)
                return ApiResults.Error(400, $"terminal_id must be at most {MaxTerminalIdLength} characters.");

            var (token, expiresAt) = tokens.CreateToken(terminalId);
            return Results.Ok(new TokenResponse(token, expiresAt, TokenService.StoreId.ToString().ToUpperInvariant()));
        });

        // The public signing key, so other services can check the API's tokens without sharing a secret.
        app.MapGet("/.well-known/jwks.json", (TokenService tokens) => Results.Ok(tokens.Jwks()));
    }
}
