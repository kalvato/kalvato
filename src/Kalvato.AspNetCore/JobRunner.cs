using System.Threading.Channels;
using Kalvato.Engine;
using Kalvato.Files;
using Kalvato.Languages;
using Kalvato.Transfer;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Kalvato.AspNetCore;

/// <summary>What a job works with. It reports how far it is through <see cref="Job"/>.</summary>
internal sealed class JobRun(KalvatoContext context, Job job, CancellationTokenSource stop)
{
    private readonly CancellationTokenSource _stop = stop;

    public KalvatoContext Context { get; } = context;

    /// <summary>The newest state. The runner stores it every second.</summary>
    public Job Job { get; set; } = job;

    /// <summary>A file on this computer that disappears when the job ends.</summary>
    public FileStream CreateFile() => new(Path.Combine(Path.GetTempPath(), $"kalvato-{Guid.NewGuid():N}.tmp"), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 65536, FileOptions.DeleteOnClose | FileOptions.Asynchronous);

    /// <summary>Moves a finished file to the file store, where every server can read it.</summary>
    public async Task StoreAsync(Stream file, string name, bool isProblems = false)
    {
        file.Position = 0;
        await Context.Get<IFileStore>().SaveAsync(JobRunner.FileOf(Job.Id, name), file, FileTypes.ContentType(name), Context.CancellationToken);
        Job = isProblems ? Job with { ProblemsName = name } : Job with { FileName = name };
    }

    public void Stop() => _stop.Cancel();
}

/// <summary>Runs work after the request that started it has ended, as the same user.</summary>
internal sealed class JobRunner(IServiceScopeFactory scopes, ILogger<JobRunner> logger) : BackgroundService
{
    private const int Parallel = 2;

    /// <summary>Work that ends this fast does not leave a message.</summary>
    private static readonly TimeSpan Short = TimeSpan.FromSeconds(5);

    private readonly Channel<Item> _items = Channel.CreateBounded<Item>(new BoundedChannelOptions(200) { FullMode = BoundedChannelFullMode.DropWrite });

    public static string FileOf(Guid id, string name) => $"kalvato-jobs/{id:N}/{name}";

    /// <summary>Starts a job and waits a moment, because most jobs end almost at once.</summary>
    /// <param name="request">The request that starts it.</param>
    /// <param name="title">What it does.</param>
    /// <param name="work">The work.</param>
    /// <param name="link">Where the message about the result leads. Null for the finished file.</param>
    public async Task<Job> StartAsync(PanelRequest request, string title, Func<JobRun, Task> work, string? link = null)
    {
        var (http, engine) = (request.Http, request.Engine);
        await CleanAsync(request);
        if (_items.Reader.Count >= 200)
        {
            throw new KalvatoException(FailureReason.Invalid, "Too much is going on right now. Try again in a few minutes.");
        }

        var job = await engine.Jobs.AddAsync(http.RequestServices, new Job { Title = title, UserId = request.Context.UserId ?? "" }, http.RequestAborted);
        var item = new Item(engine, job, request.Context, Copy(http), link ?? $"{http.Request.PathBase.ToUriComponent()}{PanelMetadata.Address(http)}api/jobs/{job.Id}/file", work, Text.Language);
        await _items.Writer.WriteAsync(item, http.RequestAborted);
        await Task.WhenAny(item.Ended.Task, Task.Delay(1500, http.RequestAborted));
        return await engine.Jobs.FindAsync(http.RequestServices, job.Id, job.UserId, http.RequestAborted) ?? job;
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.WhenAll(Enumerable.Range(0, Parallel).Select(_ => Task.Run(async () =>
    {
        await foreach (var item in _items.Reader.ReadAllAsync(stoppingToken))
        {
            await RunAsync(item, stoppingToken);
        }
    }, stoppingToken)));

    private async Task RunAsync(Item item, CancellationToken stopping)
    {
        Text.Language = item.Language;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        await using var scope = scopes.CreateAsyncScope();

        // Code of the app that asks who the user is, such as a filter of its DbContext, gets the same answer as during the request.
        if (scope.ServiceProvider.GetService<IHttpContextAccessor>() is { } accessor)
        {
            item.Http.RequestServices = scope.ServiceProvider;
            accessor.HttpContext = item.Http;
        }

        var context = item.Context.In(scope.ServiceProvider, stop.Token);
        var run = new JobRun(context, item.Job with { State = JobState.Running }, stop);
        using var reporting = new CancellationTokenSource();
        var report = Task.CompletedTask;
        try
        {
            if (!await item.Engine.Jobs.UpdateAsync(scope.ServiceProvider, run.Job, stop.Token))
            {
                return;
            }

            report = ReportAsync(item.Engine, run, reporting.Token);
            await item.Work(run);
            run.Job = run.Job with { State = JobState.Done };
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            run.Job = run.Job with { State = JobState.Failed, Message = Text.Get("The app stopped while this was running. Rows that were already saved are kept.") };
        }
        catch (Exception error)
        {
            if (error is not KalvatoException)
            {
                logger.LogError(error, "The job '{Title}' failed.", item.Job.Title);
            }

            run.Job = run.Job with { State = JobState.Failed, Message = Text.Get(error is KalvatoException ? error.Message : "Something went wrong. The log of the app has the details.") };
        }
        finally
        {
            await reporting.CancelAsync();
            await report;
            await FinishAsync(item, run.Job);
            item.Ended.TrySetResult();
        }
    }

    private async Task FinishAsync(Item item, Job job)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var isKept = await item.Engine.Jobs.UpdateAsync(scope.ServiceProvider, job, limit.Token);
            if (isKept && job.State is JobState.Done or JobState.Failed && PanelEngine.UtcNow(scope.ServiceProvider) - job.CreatedAt > Short && item.Engine.KeepsData(item.Context))
            {
                var text = job.Message ?? (job.Failed > 0 ? Text.Get("{count} saved, {failed} not saved.", ("count", job.Done), ("failed", job.Failed)) : Text.Get("{count} records.", ("count", job.Done)));
                await item.Engine.NotifyAsync(
                    scope.ServiceProvider, item.Context.UserId!,
                    new(Text.Get(job.State == JobState.Done ? "{name}: finished" : "{name}: stopped", ("name", job.Title)), text, job.State == JobState.Failed ? Resources.Tone.Danger : job.Failed > 0 ? Resources.Tone.Warning : Resources.Tone.Success, job.State == JobState.Done ? item.Link : null),
                    limit.Token);
            }
        }
        catch (Exception error)
        {
            logger.LogError(error, "The end of the job '{Title}' could not be stored.", job.Title);
        }
    }

    /// <summary>Stores the progress every second, in a scope of its own because the job is using the other one.</summary>
    private async Task ReportAsync(PanelEngine engine, JobRun run, CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        var (last, quiet) = (run.Job, 0);
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken))
            {
                var job = run.Job;
                if (job == last && ++quiet < 20)
                {
                    continue;
                }

                (last, quiet) = (job, 0);
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    if (!await engine.Jobs.UpdateAsync(scope.ServiceProvider, job, cancellationToken))
                    {
                        run.Stop();
                        return;
                    }
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    logger.LogWarning(error, "The progress of the job '{Title}' could not be stored.", job.Title);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The job ended.
        }
    }

    /// <summary>Files can hold private data, so they are kept for one day.</summary>
    private static async Task CleanAsync(PanelRequest request)
    {
        var services = request.Http.RequestServices;
        foreach (var job in await request.Engine.Jobs.RemoveOldAsync(services, request.Http.RequestAborted))
        {
            foreach (var name in new[] { job.FileName, job.ProblemsName }.OfType<string>())
            {
                await services.GetRequiredService<IFileStore>().DeleteAsync(FileOf(job.Id, name), request.Http.RequestAborted);
            }
        }
    }

    private static DefaultHttpContext Copy(HttpContext source)
    {
        var copy = new DefaultHttpContext { User = source.User, TraceIdentifier = source.TraceIdentifier };
        (copy.Request.Method, copy.Request.Scheme, copy.Request.Host, copy.Request.PathBase, copy.Request.Path, copy.Request.QueryString) =
            (source.Request.Method, source.Request.Scheme, source.Request.Host, source.Request.PathBase, source.Request.Path, source.Request.QueryString);
        foreach (var (name, value) in source.Request.Headers.Where(header => !header.Key.StartsWith("Content-", StringComparison.OrdinalIgnoreCase)))
        {
            copy.Request.Headers[name] = value;
        }

        return copy;
    }

    private sealed record Item(PanelEngine Engine, Job Job, KalvatoContext Context, DefaultHttpContext Http, string Link, Func<JobRun, Task> Work, PanelLanguage Language)
    {
        public TaskCompletionSource Ended { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
