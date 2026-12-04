using NotesService.Common;
using Npgsql;

var builder = WebApplication.CreateBuilder(args);
builder.AddPostgres();
builder.AddServiceClient("accounts", "AccountsUrl");
builder.Services.AddSingleton<AccountClient>();

var app = builder.Build();
app.UseApiErrors();
app.MapDatabaseHealth("/api/v1/tags/health");

await app.InitializeDatabase("""
    CREATE SCHEMA IF NOT EXISTS tags;
    CREATE TABLE IF NOT EXISTS tags.tags (
        id uuid PRIMARY KEY,
        user_id uuid NOT NULL,
        name text NOT NULL,
        normalized_name text NOT NULL,
        UNIQUE (user_id, normalized_name)
    );
    """);

var tags = app.MapGroup("/api/v1/tags");
tags.MapGet("", ListTags);
tags.MapPost("", CreateTag);
app.Run();

static async Task<IResult> ListTags(HttpContext context, AccountClient accounts,
    NpgsqlDataSource database, CancellationToken cancellation)
{
    if (await accounts.GetUser(context.Request, cancellation) is not Guid userId)
        return ServiceSetup.Unauthorized(context);

    await using var command = database.CreateCommand("""
        SELECT id, name FROM tags.tags WHERE user_id = $1 ORDER BY normalized_name
        """);
    command.Parameters.AddWithValue(userId);
    await using var reader = await command.ExecuteReaderAsync(cancellation);
    var items = new List<Tag>();
    while (await reader.ReadAsync(cancellation))
        items.Add(new Tag(reader.GetGuid(0), reader.GetString(1)));

    return Results.Ok(items);
}

static async Task<IResult> CreateTag(TagInput input, HttpContext context, AccountClient accounts,
    NpgsqlDataSource database, CancellationToken cancellation)
{
    if (await accounts.GetUser(context.Request, cancellation) is not Guid userId)
        return ServiceSetup.Unauthorized(context);
    if (input.Name?.Trim() is not { Length: > 0 and <= 60 } name)
        return Results.BadRequest(new { error = "Tag name must contain 1–60 characters." });

    var tag = new Tag(Guid.NewGuid(), name);
    await using var command = database.CreateCommand("""
        INSERT INTO tags.tags (id, user_id, name, normalized_name)
        VALUES ($1, $2, $3, $4) ON CONFLICT (user_id, normalized_name) DO NOTHING
        """);
    command.Parameters.AddWithValue(tag.Id);
    command.Parameters.AddWithValue(userId);
    command.Parameters.AddWithValue(name);
    command.Parameters.AddWithValue(name.ToLowerInvariant());

    return await command.ExecuteNonQueryAsync(cancellation) == 1
        ? Results.Json(tag, statusCode: StatusCodes.Status201Created)
        : Results.Conflict(new { error = "A tag with this name already exists." });
}

record Tag(Guid Id, string Name);
record TagInput(string? Name);
