using Butler.Core.Infrastructure;
using Butler.Core.Models;

var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();

var dbPath = builder.Configuration["DbPath"] ?? "butler.db";
using var store = new SqliteEventStore($"Data Source={dbPath}");

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

app.MapPost("/events", (BehaviorEvent evt) =>
{
    store.Append(evt);
    return Results.Created("/events", evt);
});

app.MapGet("/events", () => Results.Ok(store.GetAll()));

app.Run();
