using Butler.Core.Abstractions;
using Butler.Core.Infrastructure;
using Butler.Core.Mining;
using Butler.Core.Models;
using Butler.Core.Predictors;
using Butler.Core.Services;

var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();

var dbPath = builder.Configuration["DbPath"] ?? "butler.db";
using var store = new SqliteEventStore($"Data Source={dbPath}");

var deepseekKey = builder.Configuration["DeepSeek:ApiKey"]
    ?? Environment.GetEnvironmentVariable("DEEPSEEK_API_KEY");
ILLMProvider llm = string.IsNullOrWhiteSpace(deepseekKey)
    ? new NullLLMProvider()
    : DeepSeekLLMProvider.Create(deepseekKey);

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

app.MapPost("/events", (BehaviorEvent evt) =>
{
    store.Append(evt);
    return Results.Created("/events", evt);
});

app.MapGet("/events", () => Results.Ok(store.GetAll()));

app.MapGet("/mine", () => Results.Ok(
    new BehaviorMiner(minEvents: 2, minConfidence: 0.5).Mine(store.GetAll())));

app.MapPost("/predict", (PredictRequest request) =>
{
    var symbols = store.GetAll().Select(e => e.ActionType).ToList();
    var predictor = new NGramPredictor(2);
    predictor.Train(symbols);

    var result = predictor.Predict(request.Recent);
    return result is null
        ? Results.NotFound(new { reason = "insufficient data or unknown context" })
        : Results.Ok(result);
});

app.MapPost("/intent", async (IntentRequest request) =>
{
    var service = new IntentService(llm);
    var result = await service.ResolveAsync(request.Input, request.States);
    return result is null
        ? Results.NotFound(new { reason = "intent not recognized" })
        : Results.Ok(result);
});

app.MapPost("/name", async (CandidateState candidate) =>
{
    var name = await new CandidateNamer(llm).NameAsync(candidate);
    return name is null
        ? Results.NotFound(new { reason = "naming unavailable" })
        : Results.Ok(new { name });
});

app.Run();

public sealed record PredictRequest(IReadOnlyList<string> Recent);
public sealed record IntentRequest(string Input, IReadOnlyList<State> States);
