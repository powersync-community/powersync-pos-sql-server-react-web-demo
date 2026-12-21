using System.Text.Json;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using PosApi;
using PosApi.Auth;
using PosApi.Data;
using PosApi.Endpoints;

var settings = Settings.FromEnvironment();
var (signingKey, keyGenerated) = TokenService.LoadOrCreateKey(settings.KeyPath);

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddDbContext<PosDb>(o => o.UseSqlServer(settings.ConnectionString));

builder.Services.ConfigureHttpJsonOptions(o =>
    o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower);
// Send unreadable request bodies through the exception handler below, so they get the error shape too.
builder.Services.Configure<RouteHandlerOptions>(o => o.ThrowOnBadRequest = true);

// The app runs in the browser on another origin (the Vite dev server), so allow it (CORS_ORIGINS in .env).
builder.Services.AddCors(o => o.AddDefaultPolicy(p =>
    p.WithOrigins(settings.CorsOrigins).AllowAnyHeader().AllowAnyMethod()));

// Auth: RS256 JWTs whose `sub` is the terminal ID (see AuthEndpoints for how they're issued).
// The API checks its own tokens with the key directly; other services use /.well-known/jwks.json.
builder.Services.AddSingleton(new TokenService(signingKey));
builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(o =>
    {
        o.MapInboundClaims = false; // keep `sub` as `sub`
        o.TokenValidationParameters = new TokenValidationParameters
        {
            ValidIssuer = TokenService.Issuer,
            ValidAudience = TokenService.Audience,
            IssuerSigningKey = signingKey,
            ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
            ClockSkew = TimeSpan.FromSeconds(30),
        };
        o.Events = new JwtBearerEvents
        {
            // Use the API's error shape for 401s.
            OnChallenge = async context =>
            {
                context.HandleResponse();
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await context.Response.WriteAsJsonAsync(new ErrorResponse("A valid bearer token is required."));
            },
        };
    });
builder.Services.AddAuthorization();

var app = builder.Build();

if (keyGenerated)
    app.Logger.LogInformation("Generated the JWT signing key at {Path}", settings.KeyPath);

// Unhandled errors (and unreadable request bodies) also use the { "error": "..." } shape.
app.UseExceptionHandler(errorApp => errorApp.Run(async context =>
{
    var error = context.Features.Get<IExceptionHandlerFeature>()?.Error;
    var (status, message) = error is BadHttpRequestException bad
        ? (bad.StatusCode, "The request body is not valid.")
        : (StatusCodes.Status500InternalServerError, "Something went wrong on the server.");
    context.Response.StatusCode = status;
    await context.Response.WriteAsJsonAsync(new ErrorResponse(message));
}));

app.UseCors(); // before auth, so preflights and 401s carry the CORS headers
app.UseAuthentication();
app.UseAuthorization();

app.MapAuthEndpoints();
app.MapSalesEndpoints();

app.Run();
