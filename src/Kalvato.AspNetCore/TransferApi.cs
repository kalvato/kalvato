using Kalvato.Engine;
using Kalvato.Files;
using Kalvato.Languages;
using Kalvato.Transfer;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Net.Http.Headers;

namespace Kalvato.AspNetCore;

/// <summary>Imports and exports.</summary>
internal static class TransferApi
{
    /// <summary>Starts to write the records of a list to a file.</summary>
    public static async Task<object?> ExportAsync(PanelRequest request, ResourceView view)
    {
        var wanted = await request.ReadAsync<ExportRequest>();

        // A mistake in the request is answered now, not in the background.
        await request.Engine.CheckExportAsync(request.Context, view, wanted);
        var label = view.Relation?.Label ?? view.Resource.PluralLabel;
        var name = $"{Resources.Names.Slug(label)}-{DateTime.UtcNow:yyyy-MM-dd}{(wanted.Format == ExportFormat.Excel ? ".xlsx" : ".csv")}";
        return await Runner(request).StartAsync(request, Text.Get("Export of {name}", ("name", Text.Inside(label))), async run =>
        {
            await using var file = run.CreateFile();
            var count = await request.Engine.ExportAsync(run.Context, await ReopenAsync(request, run), wanted, file, done =>
            {
                run.Job = run.Job with { Done = done };
                return Task.CompletedTask;
            });
            run.Job = run.Job with { Done = count, Total = count };
            await run.StoreAsync(file, name);
        });
    }

    /// <summary>Receives a file and says what is in it. Nothing is saved yet.</summary>
    public static async Task<object?> PlanAsync(PanelRequest request, ResourceView view)
    {
        var http = request.Http;
        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size)
        {
            size.MaxRequestBodySize = PanelEngine.ImportBytes + 1;
        }

        var content = await ReadAsync(http.Request.Body, http.RequestAborted);
        var plan = await request.Engine.PlanImportAsync(request.Context, view, content);
        var name = $"kalvato-jobs/{Guid.NewGuid():N}.csv";
        await http.RequestServices.GetRequiredService<IFileStore>().SaveAsync(name, new MemoryStream(content), "text/csv", http.RequestAborted);
        return new { file = http.RequestServices.GetRequiredService<IUploadSigner>().Sign(name, Purpose(request, view)), plan };
    }

    /// <summary>Starts to save the rows of a file.</summary>
    public static async Task<object?> ImportAsync(PanelRequest request, ResourceView view)
    {
        var http = request.Http;
        var wanted = await request.ReadAsync<ImportRequest>();
        var files = http.RequestServices.GetRequiredService<IFileStore>();
        var source = http.RequestServices.GetRequiredService<IUploadSigner>().Read(wanted.File ?? "", Purpose(request, view));
        await using var stored = (source is null ? null : await files.OpenAsync(source, http.RequestAborted))
            ?? throw new KalvatoException(FailureReason.Invalid, "Upload the file again.");
        var content = await ReadAsync(stored, http.RequestAborted);
        var plan = await request.Engine.PlanImportAsync(request.Context, view, content);
        var label = view.Relation?.Label ?? view.Resource.PluralLabel;
        var log = http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Kalvato");
        var page = $"{http.Request.PathBase.ToUriComponent()}{PanelMetadata.Address(http)}{view.Resource.Name}";
        return await Runner(request).StartAsync(request, Text.Get("Import of {name}", ("name", Text.Inside(label))), async run =>
        {
            run.Job = run.Job with { Total = plan.Rows };
            await using var problems = run.CreateFile();
            try
            {
                await request.Engine.ImportAsync(run.Context, await ReopenAsync(request, run), wanted, content, problems, now =>
                {
                    run.Job = run.Job with { Done = now.Saved, Failed = now.Failed };
                    return Task.CompletedTask;
                }, error => log.LogError(error, "A row of an import could not be saved."));
            }
            finally
            {
                await run.Context.Get<IFileStore>().DeleteAsync(source!, CancellationToken.None);
            }

            if (run.Job.Failed > 0)
            {
                await run.StoreAsync(problems, $"{Resources.Names.Slug(label)}-not-saved.csv", isProblems: true);
            }
        }, view.Via is null ? page : null);
    }

    /// <summary>Says how far a job is.</summary>
    public static async Task<object?> JobAsync(PanelRequest request) => await FindAsync(request);

    /// <summary>Stops a job. Rows that are already saved stay.</summary>
    public static async Task<object?> StopAsync(PanelRequest request)
    {
        var job = await FindAsync(request);
        if (job.State is JobState.Waiting or JobState.Running)
        {
            await request.Engine.Jobs.UpdateAsync(request.Http.RequestServices, job = job with { State = JobState.Cancelled }, request.Http.RequestAborted);
        }

        return job;
    }

    /// <summary>Sends the file of a finished job to the person who started it.</summary>
    public static async Task<object?> FileAsync(PanelRequest request)
    {
        var http = request.Http;
        var job = await FindAsync(request);
        var name = http.Request.Query.ContainsKey("problems") ? job.ProblemsName : job.FileName;
        var content = name is null ? null : await http.RequestServices.GetRequiredService<IFileStore>().OpenAsync(JobRunner.FileOf(job.Id, name), http.RequestAborted);
        if (content is null)
        {
            throw new KalvatoException(FailureReason.NotFound, "This file does not exist any more.");
        }

        var disposition = new ContentDispositionHeaderValue("attachment");
        disposition.SetHttpFileName(name);
        http.Response.Headers.ContentDisposition = disposition.ToString();
        return Results.Stream(content, FileTypes.ContentType(name!));
    }

    private static async Task<Job> FindAsync(PanelRequest request) =>
        await request.Engine.Jobs.FindAsync(request.Http.RequestServices, Guid.Parse(request.Route("id")), request.Context.UserId ?? "", request.Http.RequestAborted)
        ?? throw new KalvatoException(FailureReason.NotFound, "This job does not exist any more.");

    /// <summary>Checks again that the user may open the list, with the services of the job.</summary>
    private static Task<ResourceView> ReopenAsync(PanelRequest request, JobRun run) =>
        request.Engine.OpenAsync(run.Context, request.Route("resource"), request.OptionalRoute("parent"), request.OptionalRoute("relation"));

    private static string Purpose(PanelRequest request, ResourceView view) => $"import.{view.Resource.Name}.{request.Context.UserId}.{request.Context.TenantKey}";

    private static JobRunner Runner(PanelRequest request) => request.Http.RequestServices.GetRequiredService<JobRunner>();

    private static async Task<byte[]> ReadAsync(Stream source, CancellationToken cancellationToken)
    {
        using var content = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
        {
            content.Write(buffer, 0, read);
            if (content.Length > PanelEngine.ImportBytes)
            {
                throw new KalvatoException(FailureReason.Invalid, Text.Get("The file is larger than {count} MB.", ("count", PanelEngine.ImportBytes / 1024 / 1024)));
            }
        }

        return content.ToArray();
    }
}
