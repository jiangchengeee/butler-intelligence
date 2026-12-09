using Butler.Core.Mining;
using Butler.Core.Models;
using Butler.Core.Predictors;
using Butler.Core.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Butler.Server;

public sealed record PredictRequest(IReadOnlyList<string> Recent);
public sealed record IntentRequest(string Input, IReadOnlyList<State> States);
public sealed record GamingRequest(bool Gaming);

/// <summary>本地 HTTP API 的唯一端点定义，供 Butler.Api 与桌面端内嵌服务共用。</summary>
public static class ButlerApiEndpoints
{
    public static void Map(WebApplication app, ButlerServices services)
    {
        var store = services.Store;

        app.MapGet("/health", () => Results.Ok(new
        {
            status = "ok",
            gaming = services.Llm.IsGaming,
            events = store.GetAll().Count,
            localModel = services.LocalModelEnabled
        }));

        app.MapPost("/events", (BehaviorEvent evt) =>
        {
            store.Append(evt);
            return Results.Created("/events", evt);
        });

        app.MapGet("/events", () => Results.Ok(store.GetAll()));

        app.MapGet("/mine", () => Results.Ok(
            new BehaviorMiner(minEvents: 2, minConfidence: 0.5).Mine(store.GetAll())));

        app.MapGet("/sessions", (int? minutes) =>
        {
            var segmenter = new SessionSegmenter(TimeSpan.FromMinutes(minutes ?? 30));
            return Results.Ok(segmenter.Segment(store.GetAll()));
        });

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
            var service = new IntentService(services.Llm);
            var result = await service.ResolveAsync(request.Input, request.States);
            return result is null
                ? Results.NotFound(new { reason = "intent not recognized" })
                : Results.Ok(result);
        });

        app.MapPost("/name", async (CandidateState candidate) =>
        {
            var name = await new CandidateNamer(services.Llm).NameAsync(candidate);
            return name is null
                ? Results.NotFound(new { reason = "naming unavailable" })
                : Results.Ok(new { name });
        });

        app.MapPost("/gaming", (GamingRequest request) =>
        {
            services.Llm.IsGaming = request.Gaming;
            return Results.Ok(new { gaming = services.Llm.IsGaming });
        });
    }
}
