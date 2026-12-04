using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace NotesService.Common;

public static class ServiceSetup
{
    public static void AddPostgres(this WebApplicationBuilder builder)
    {
        var connectionString = builder.Configuration.GetConnectionString("AppDb")
            ?? throw new InvalidOperationException("ConnectionStrings__AppDb is required.");
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(connectionString));
    }

    public static async Task InitializeDatabase(this WebApplication app, string sql)
    {
        var database = app.Services.GetRequiredService<NpgsqlDataSource>();
        await using var command = database.CreateCommand(sql);
        await command.ExecuteNonQueryAsync();
    }

    public static void AddServiceClient(this WebApplicationBuilder builder, string name, string key)
    {
        var serviceUrl = builder.Configuration[key]
            ?? throw new InvalidOperationException($"{key} is required.");
        var address = new Uri(serviceUrl, UriKind.Absolute);
        builder.Services.AddHttpClient(name, client =>
        {
            client.BaseAddress = address;
            client.Timeout = TimeSpan.FromSeconds(4);
        });
    }

    public static void UseApiErrors(this WebApplication app) =>
        app.UseExceptionHandler(branch => branch.Run(context =>
        {
            var error = context.Features.Get<IExceptionHandlerFeature>()?.Error;
            var status = error is HttpRequestException or OperationCanceledException or NpgsqlException
                ? StatusCodes.Status503ServiceUnavailable
                : StatusCodes.Status500InternalServerError;
            return Results.Problem(statusCode: status).ExecuteAsync(context);
        }));

    public static void MapDatabaseHealth(this WebApplication app, string path) =>
        app.MapGet(path, async (NpgsqlDataSource database, CancellationToken cancellation) =>
        {
            await using var command = database.CreateCommand("SELECT 1");
            await command.ExecuteScalarAsync(cancellation);
            return Results.Ok(new { status = "ok" });
        });

    public static AuthenticationHeaderValue? ReadBearer(this HttpRequest request)
    {
        var parsed = AuthenticationHeaderValue.TryParse(request.Headers.Authorization, out var authorization);
        return parsed && authorization?.Scheme.Equals("Bearer", StringComparison.OrdinalIgnoreCase) == true
            && authorization.Parameter is { Length: 43 }
            ? authorization
            : null;
    }

    public static IResult Unauthorized(HttpContext context)
    {
        context.Response.Headers.WWWAuthenticate = "Bearer";
        return Results.Unauthorized();
    }
}

public sealed class AccountClient(IHttpClientFactory clients)
{
    public async Task<Guid?> GetUser(HttpRequest request, CancellationToken cancellation)
    {
        var authorization = request.ReadBearer();
        if (authorization is null)
            return null;

        using var message = new HttpRequestMessage(HttpMethod.Get, "/internal/session");
        message.Headers.Authorization = authorization;
        using var response = await clients.CreateClient("accounts").SendAsync(message, cancellation);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
            return null;

        response.EnsureSuccessStatusCode();
        var session = await response.Content.ReadFromJsonAsync<Session>(cancellation)
            ?? throw new HttpRequestException("Accounts returned an empty session response.");
        return session.UserId;
    }

    private sealed record Session(Guid UserId);
}
