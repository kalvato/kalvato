using Kalvato.Engine;
using Kalvato.Languages;
using Microsoft.Extensions.DependencyInjection;

namespace Kalvato.AspNetCore;

/// <summary>Turns words into a question. The package Kalvato.Ask adds it.</summary>
internal interface IQuestionReader
{
    /// <summary>Questions to show as examples.</summary>
    IReadOnlyList<string> Examples { get; }

    /// <summary>False when people can only build questions by hand.</summary>
    bool HasModel(IServiceProvider services);

    /// <summary>Asks the language model. The result still has to pass the checks of the engine.</summary>
    Task<QuestionRequest> ReadAsync(PanelEngine engine, KalvatoContext context, string? text);
}

/// <summary>Questions about the data.</summary>
internal static class QuestionApi
{
    public static async Task<bool> IsOnAsync(PanelRequest request) =>
        request.Http.RequestServices.GetService<IQuestionReader>() is not null && (await request.Engine.QuestionResourcesAsync(Context(request))).Count > 0;

    public static async Task<object?> OpenAsync(PanelRequest request)
    {
        var reader = Reader(request);
        var hasModel = reader.HasModel(request.Http.RequestServices);
        return new
        {
            hasModel,
            examples = hasModel ? reader.Examples.Select(text => Text.Get(text)) : [],
            resources = (await request.Engine.QuestionResourcesAsync(Context(request))).Select(resource => new { resource.Name, Label = Text.Get(resource.PluralLabel) }),
            dashboards = (await request.Engine.DashboardsAsync(request.Context)).Select(dashboard => new { dashboard.Name, Title = Text.Get(dashboard.Title) }),
        };
    }

    public static async Task<object?> FieldsAsync(PanelRequest request)
    {
        _ = Reader(request);
        return await request.Engine.QuestionSchemaAsync(Context(request), request.Route("resource"));
    }

    public static async Task<object?> AskAsync(PanelRequest request)
    {
        var question = await Reader(request).ReadAsync(request.Engine, request.Context, (await request.ReadAsync<AskRequest>()).Text);
        return await request.Engine.AnswerAsync(request.Context, question);
    }

    public static async Task<object?> AnswerAsync(PanelRequest request)
    {
        _ = Reader(request);
        return await request.Engine.AnswerAsync(request.Context, await request.ReadAsync<QuestionRequest>());
    }

    public static async Task<object?> SavedAsync(PanelRequest request) =>
        await IsOnAsync(request) ? await request.Engine.SavedQuestionsAsync(request.Context, request.Query("dashboard")) : Array.Empty<SavedQuestion>();

    public static async Task<object?> SaveAsync(PanelRequest request)
    {
        _ = Reader(request);
        return await request.Engine.SaveQuestionAsync(request.Context, await request.ReadAsync<SaveQuestionRequest>());
    }

    public static async Task<object?> RemoveAsync(PanelRequest request)
    {
        await request.Engine.RemoveQuestionAsync(request.Context, Guid.Parse(request.Route("id")));
        return null;
    }

    private static KalvatoContext Context(PanelRequest request) => PanelEngine.ForQuestion(request.Context, request.Context.CancellationToken);

    private static IQuestionReader Reader(PanelRequest request) =>
        request.Http.RequestServices.GetService<IQuestionReader>() ?? throw new KalvatoException(FailureReason.NotFound, "This page does not exist or you cannot open it.");

    private sealed record AskRequest(string? Text);
}
