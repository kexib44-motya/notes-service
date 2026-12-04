using System.Net.Http.Json;
using NotesService.Common;
using Npgsql;

var builder = WebApplication.CreateBuilder(args);
builder.AddPostgres();
builder.AddServiceClient("accounts", "AccountsUrl");
builder.AddServiceClient("tags", "TagsUrl");
builder.Services.AddSingleton<AccountClient>();

var app = builder.Build();
app.UseApiErrors();
app.MapDatabaseHealth("/api/v1/notes/health");

await app.InitializeDatabase("""
    CREATE SCHEMA IF NOT EXISTS notes;
    CREATE TABLE IF NOT EXISTS notes.notes (
        id uuid PRIMARY KEY,
        user_id uuid NOT NULL,
        title text NOT NULL,
        body text NOT NULL,
        tag_ids uuid[] NOT NULL,
        updated_at timestamptz NOT NULL DEFAULT now(),
        search_document tsvector GENERATED ALWAYS AS
            (to_tsvector('simple', title || ' ' || body)) STORED
    );
    CREATE INDEX IF NOT EXISTS notes_user_updated_idx ON notes.notes (user_id, updated_at DESC);
    CREATE INDEX IF NOT EXISTS notes_search_idx ON notes.notes USING gin (search_document);
    """);

var notes = app.MapGroup("/api/v1/notes");
notes.MapPost("", CreateNote);
notes.MapGet("", ListNotes);
notes.MapGet("/{id:guid}", GetNote);
notes.MapPut("/{id:guid}", UpdateNote);
notes.MapDelete("/{id:guid}", DeleteNote);
app.Run();

static async Task<IResult> CreateNote(NoteInput input, HttpContext context, AccountClient accounts,
    IHttpClientFactory clients, NpgsqlDataSource database, CancellationToken cancellation)
{
    if (await accounts.GetUser(context.Request, cancellation) is not Guid userId)
        return ServiceSetup.Unauthorized(context);

    var draft = ToDraft(input);
    if (draft is null)
        return InvalidNote();
    if (!await TagsBelongToUser(draft.TagIds, context.Request, clients, cancellation))
        return InvalidTags();

    await using var command = database.CreateCommand("""
        INSERT INTO notes.notes (id, user_id, title, body, tag_ids)
        VALUES ($1, $2, $3, $4, $5)
        RETURNING id, title, body, tag_ids, updated_at
        """);
    BindNote(command, Guid.NewGuid(), userId, draft);
    var note = await ReadOne(command, cancellation);
    return Results.Created($"/api/v1/notes/{note!.Id}", note);
}

static async Task<IResult> ListNotes(string? q, Guid? tagId, HttpContext context, AccountClient accounts,
    NpgsqlDataSource database, CancellationToken cancellation)
{
    if (await accounts.GetUser(context.Request, cancellation) is not Guid userId)
        return ServiceSetup.Unauthorized(context);

    var search = q?.Trim() ?? "";
    if (search.Length > 200)
        return Results.BadRequest(new { error = "Search query must contain at most 200 characters." });

    await using var command = database.CreateCommand("""
        SELECT id, title, body, tag_ids, updated_at
        FROM notes.notes
        WHERE user_id = $1
          AND ($2 = '' OR search_document @@ websearch_to_tsquery('simple', $2))
          AND ($3::uuid IS NULL OR $3 = ANY (tag_ids))
        ORDER BY updated_at DESC, id
        """);
    command.Parameters.AddWithValue(userId);
    command.Parameters.AddWithValue(search);
    command.Parameters.AddWithValue(NpgsqlTypes.NpgsqlDbType.Uuid, (object?)tagId ?? DBNull.Value);
    await using var reader = await command.ExecuteReaderAsync(cancellation);
    var items = new List<Note>();
    while (await reader.ReadAsync(cancellation))
        items.Add(ReadNote(reader));

    return Results.Ok(items);
}

static async Task<IResult> GetNote(Guid id, HttpContext context, AccountClient accounts,
    NpgsqlDataSource database, CancellationToken cancellation)
{
    if (await accounts.GetUser(context.Request, cancellation) is not Guid userId)
        return ServiceSetup.Unauthorized(context);

    await using var command = database.CreateCommand("""
        SELECT id, title, body, tag_ids, updated_at
        FROM notes.notes WHERE id = $1 AND user_id = $2
        """);
    command.Parameters.AddWithValue(id);
    command.Parameters.AddWithValue(userId);
    var note = await ReadOne(command, cancellation);
    return note is null ? Results.NotFound() : Results.Ok(note);
}

static async Task<IResult> UpdateNote(Guid id, NoteInput input, HttpContext context, AccountClient accounts,
    IHttpClientFactory clients, NpgsqlDataSource database, CancellationToken cancellation)
{
    if (await accounts.GetUser(context.Request, cancellation) is not Guid userId)
        return ServiceSetup.Unauthorized(context);

    var draft = ToDraft(input);
    if (draft is null)
        return InvalidNote();
    if (!await TagsBelongToUser(draft.TagIds, context.Request, clients, cancellation))
        return InvalidTags();

    await using var command = database.CreateCommand("""
        UPDATE notes.notes
        SET title = $3, body = $4, tag_ids = $5, updated_at = now()
        WHERE id = $1 AND user_id = $2
        RETURNING id, title, body, tag_ids, updated_at
        """);
    BindNote(command, id, userId, draft);
    var note = await ReadOne(command, cancellation);
    return note is null ? Results.NotFound() : Results.Ok(note);
}

static async Task<IResult> DeleteNote(Guid id, HttpContext context, AccountClient accounts,
    NpgsqlDataSource database, CancellationToken cancellation)
{
    if (await accounts.GetUser(context.Request, cancellation) is not Guid userId)
        return ServiceSetup.Unauthorized(context);

    await using var command = database.CreateCommand("DELETE FROM notes.notes WHERE id = $1 AND user_id = $2");
    command.Parameters.AddWithValue(id);
    command.Parameters.AddWithValue(userId);
    return await command.ExecuteNonQueryAsync(cancellation) == 1 ? Results.NoContent() : Results.NotFound();
}

static async Task<bool> TagsBelongToUser(Guid[] tagIds, HttpRequest request,
    IHttpClientFactory clients, CancellationToken cancellation)
{
    if (tagIds.Length == 0)
        return true;

    using var message = new HttpRequestMessage(HttpMethod.Get, "/api/v1/tags");
    message.Headers.Authorization = request.ReadBearer();
    using var response = await clients.CreateClient("tags").SendAsync(message, cancellation);
    response.EnsureSuccessStatusCode();
    var tags = await response.Content.ReadFromJsonAsync<TagReference[]>(cancellation)
        ?? throw new HttpRequestException("Tags returned an empty response.");
    var ownedTagIds = tags.Select(tag => tag.Id).ToHashSet();
    return tagIds.All(ownedTagIds.Contains);
}

static NoteDraft? ToDraft(NoteInput input)
{
    if (input.Title?.Trim() is not { Length: > 0 and <= 160 } title
        || input.Body is not { Length: <= 20000 } body
        || input.TagIds is { Length: > 20 })
        return null;

    return new NoteDraft(title, body, input.TagIds?.Distinct().ToArray() ?? []);
}

static void BindNote(NpgsqlCommand command, Guid id, Guid userId, NoteDraft draft)
{
    command.Parameters.AddWithValue(id);
    command.Parameters.AddWithValue(userId);
    command.Parameters.AddWithValue(draft.Title);
    command.Parameters.AddWithValue(draft.Body);
    command.Parameters.AddWithValue(draft.TagIds);
}

static async Task<Note?> ReadOne(NpgsqlCommand command, CancellationToken cancellation)
{
    await using var reader = await command.ExecuteReaderAsync(cancellation);
    return await reader.ReadAsync(cancellation) ? ReadNote(reader) : null;
}

static Note ReadNote(NpgsqlDataReader reader) =>
    new(reader.GetGuid(0), reader.GetString(1), reader.GetString(2),
        reader.GetFieldValue<Guid[]>(3), reader.GetDateTime(4));

static IResult InvalidNote() => Results.BadRequest(new
{
    error = "Use a title of 1–160 characters, a body of up to 20,000 characters and up to 20 tag IDs."
});

static IResult InvalidTags() => Results.BadRequest(new { error = "Select tags from your own tag list." });

record NoteInput(string? Title, string? Body, Guid[]? TagIds);
record NoteDraft(string Title, string Body, Guid[] TagIds);
record Note(Guid Id, string Title, string Body, Guid[] TagIds, DateTime UpdatedAt);
record TagReference(Guid Id);
