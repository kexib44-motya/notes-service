using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using NotesService.Common;
using Npgsql;

var builder = WebApplication.CreateBuilder(args);
builder.AddPostgres();
builder.Services.AddSingleton<IPasswordHasher<string>, PasswordHasher<string>>();

var app = builder.Build();
app.UseApiErrors();
app.MapDatabaseHealth("/api/v1/accounts/health");

await app.InitializeDatabase("""
    CREATE SCHEMA IF NOT EXISTS accounts;
    CREATE TABLE IF NOT EXISTS accounts.users (
        id uuid PRIMARY KEY,
        email text UNIQUE NOT NULL,
        password_hash text NOT NULL
    );
    CREATE TABLE IF NOT EXISTS accounts.sessions (
        token_hash bytea PRIMARY KEY,
        user_id uuid NOT NULL REFERENCES accounts.users(id),
        expires_at timestamptz NOT NULL
    );
    """);

var accounts = app.MapGroup("/api/v1/accounts");
accounts.MapPost("/register", Register);
accounts.MapPost("/login", Login);
app.MapGet("/internal/session", ReadSession);
app.Run();

static async Task<IResult> Register(Credentials input, IPasswordHasher<string> hasher,
    NpgsqlDataSource database, CancellationToken cancellation)
{
    var email = NormalizeEmail(input.Email);
    if (email is null || !MailAddress.TryCreate(email, out var address) || address.Address != email)
        return Results.BadRequest(new { error = "Enter a valid email address." });
    if (input.Password is not { Length: >= 8 and <= 128 } password)
        return Results.BadRequest(new { error = "Password must contain 8–128 characters." });

    var userId = Guid.NewGuid();
    await using var command = database.CreateCommand("""
        INSERT INTO accounts.users (id, email, password_hash)
        VALUES ($1, $2, $3)
        ON CONFLICT (email) DO NOTHING
        """);
    command.Parameters.AddWithValue(userId);
    command.Parameters.AddWithValue(email);
    command.Parameters.AddWithValue(hasher.HashPassword(email, password));

    return await command.ExecuteNonQueryAsync(cancellation) == 1
        ? Results.Json(new { userId, email }, statusCode: StatusCodes.Status201Created)
        : Results.Conflict(new { error = "An account with this email already exists." });
}

static async Task<IResult> Login(Credentials input, IPasswordHasher<string> hasher,
    NpgsqlDataSource database, HttpContext context, CancellationToken cancellation)
{
    var email = NormalizeEmail(input.Email);
    if (email is null || input.Password is not { Length: >= 8 and <= 128 } password)
        return ServiceSetup.Unauthorized(context);

    Guid userId;
    await using (var query = database.CreateCommand(
        "SELECT id, password_hash FROM accounts.users WHERE email = $1"))
    {
        query.Parameters.AddWithValue(email);
        await using var reader = await query.ExecuteReaderAsync(cancellation);
        if (!await reader.ReadAsync(cancellation)
            || hasher.VerifyHashedPassword(email, reader.GetString(1), password)
                == PasswordVerificationResult.Failed)
            return ServiceSetup.Unauthorized(context);

        userId = reader.GetGuid(0);
    }

    var token = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
    var expiresAt = DateTime.UtcNow.AddHours(24);
    await using var command = database.CreateCommand("""
        INSERT INTO accounts.sessions (token_hash, user_id, expires_at) VALUES ($1, $2, $3)
        """);
    command.Parameters.AddWithValue(HashToken(token));
    command.Parameters.AddWithValue(userId);
    command.Parameters.AddWithValue(expiresAt);
    await command.ExecuteNonQueryAsync(cancellation);

    context.Response.Headers.CacheControl = "no-store";
    return Results.Ok(new { token, tokenType = "Bearer", expiresAt });
}

static async Task<IResult> ReadSession(HttpContext context, NpgsqlDataSource database,
    CancellationToken cancellation)
{
    var authorization = context.Request.ReadBearer();
    if (authorization?.Parameter is not { } token)
        return ServiceSetup.Unauthorized(context);

    await using var command = database.CreateCommand("""
        SELECT user_id FROM accounts.sessions WHERE token_hash = $1 AND expires_at > now()
        """);
    command.Parameters.AddWithValue(HashToken(token));
    return await command.ExecuteScalarAsync(cancellation) is Guid userId
        ? Results.Ok(new { userId })
        : ServiceSetup.Unauthorized(context);
}

static string? NormalizeEmail(string? email) =>
    email?.Trim() is { Length: > 0 and <= 254 } value ? value.ToLowerInvariant() : null;

static byte[] HashToken(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));

record Credentials(string? Email, string? Password);
