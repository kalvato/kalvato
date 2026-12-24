using System.Collections.Concurrent;
using System.Globalization;
using Kalvato.Data;
using Kalvato.Storage;

namespace Kalvato.Transfer;

/// <summary>How far a job is.</summary>
public enum JobState
{
    /// <summary>It waits for other jobs.</summary>
    Waiting,

    /// <summary>It is running.</summary>
    Running,

    /// <summary>It is finished.</summary>
    Done,

    /// <summary>It stopped because of a problem.</summary>
    Failed,

    /// <summary>The user stopped it.</summary>
    Cancelled,
}

/// <summary>Work that goes on after the request that started it, such as an export.</summary>
public sealed record Job
{
    /// <summary>The identifier.</summary>
    public Guid Id { get; init; } = Guid.NewGuid();

    /// <summary>What it does, for example "Export of orders".</summary>
    public required string Title { get; init; }

    /// <summary>How far it is.</summary>
    public JobState State { get; init; }

    /// <summary>Rows that are finished.</summary>
    public int Done { get; init; }

    /// <summary>All rows, when the number is known.</summary>
    public int? Total { get; init; }

    /// <summary>Rows that could not be saved.</summary>
    public int Failed { get; init; }

    /// <summary>What went wrong.</summary>
    public string? Message { get; init; }

    /// <summary>The name of the finished file.</summary>
    public string? FileName { get; init; }

    /// <summary>The name of the file with the rows that could not be saved.</summary>
    public string? ProblemsName { get; init; }

    internal string UserId { get; init; } = "";

    internal DateTime CreatedAt { get; init; }

    internal DateTime UpdatedAt { get; init; }
}

/// <summary>Remembers jobs in the database, so that every server of an app knows them. Without tables they are kept in memory.</summary>
internal sealed class JobStore(PanelStore store, string panel)
{
    /// <summary>A server reports every few seconds. One that is silent for this long has stopped.</summary>
    private static readonly TimeSpan Silence = TimeSpan.FromMinutes(2);

    private readonly ConcurrentDictionary<Guid, Job> _memory = new();

    public async Task<Job> AddAsync(IServiceProvider services, Job job, CancellationToken cancellationToken)
    {
        var now = Now(services);
        job = job with { CreatedAt = now, UpdatedAt = now };
        if (store.IsEnabled)
        {
            try
            {
                await store.RunAsync(services, false, session => session.ExecuteAsync(
                    "insert into kalvato.job (id, panel, user_id, title, state, done, failed, created_at, updated_at) values (@p0, @p1, @p2, @p3, @p4, 0, 0, @p5, @p5)",
                    job.Id, panel, job.UserId, job.Title, job.State.ToString(), now), cancellationToken);
                return job;
            }
            catch (KalvatoConfigurationException)
            {
                // The tables are missing. The panel works without them.
            }
        }

        return _memory[job.Id] = job;
    }

    /// <summary>Stores the progress. Returns false when the user stopped the job.</summary>
    public async Task<bool> UpdateAsync(IServiceProvider services, Job job, CancellationToken cancellationToken)
    {
        job = job with { UpdatedAt = Now(services) };
        if (_memory.TryGetValue(job.Id, out var old))
        {
            return old.State != JobState.Cancelled && _memory.TryUpdate(job.Id, job, old);
        }

        return await store.RunAsync(services, false, session => session.ExecuteAsync(
            "update kalvato.job set state = @p1, done = @p2, total = @p3, failed = @p4, message = @p5, file_name = @p6, problems_name = @p7, updated_at = @p8 where id = @p0 and state <> 'Cancelled'",
            job.Id, job.State.ToString(), job.Done, job.Total, job.Failed, job.Message, job.FileName, job.ProblemsName, job.UpdatedAt), cancellationToken) == 1;
    }

    /// <summary>Returns a job of one user.</summary>
    public async Task<Job?> FindAsync(IServiceProvider services, Guid id, string userId, CancellationToken cancellationToken)
    {
        var job = _memory.GetValueOrDefault(id);
        if (job is null && store.IsEnabled)
        {
            job = (await store.RunAsync(services, false, session => session.ListAsync("select * from kalvato.job where id = @p0 and panel = @p1", Read, id, panel), cancellationToken)).FirstOrDefault();
        }

        return job is null || job.UserId != userId ? null
            : job.State is JobState.Waiting or JobState.Running && Now(services) - job.UpdatedAt > Silence
                ? job with { State = JobState.Failed, Message = "The app stopped while this was running. Rows that were already saved are kept." }
            : job;
    }

    /// <summary>Forgets jobs that are older than a day, and returns them so that their files can go too.</summary>
    public async Task<IReadOnlyList<Job>> RemoveOldAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        var limit = Now(services).AddDays(-1);
        var old = _memory.Values.Where(job => job.UpdatedAt < limit).ToList();
        old.ForEach(job => _memory.TryRemove(job.Id, out _));
        if (store.IsEnabled)
        {
            try
            {
                old.AddRange(await store.RunAsync(services, true, async session =>
                {
                    var jobs = await session.ListAsync("select * from kalvato.job where updated_at < @p0 and panel = @p1", Read, limit, panel);
                    foreach (var job in jobs)
                    {
                        await session.ExecuteAsync("delete from kalvato.job where id = @p0", job.Id);
                    }

                    return jobs;
                }, cancellationToken));
            }
            catch (KalvatoConfigurationException)
            {
                // Nothing is stored there.
            }
        }

        return old;
    }

    private static Job Read(StoreRow row) => new()
    {
        Id = (Guid)row["id"]!,
        UserId = row.Text("user_id"),
        Title = row.Text("title"),
        State = Enum.Parse<JobState>(row.Text("state")),
        Done = Convert.ToInt32(row["done"], CultureInfo.InvariantCulture),
        Total = row["total"] as int?,
        Failed = Convert.ToInt32(row["failed"], CultureInfo.InvariantCulture),
        Message = row["message"] as string,
        FileName = row["file_name"] as string,
        ProblemsName = row["problems_name"] as string,
        CreatedAt = row.Time("created_at")!.Value,
        UpdatedAt = row.Time("updated_at")!.Value,
    };

    private static DateTime Now(IServiceProvider services) => Engine.PanelEngine.UtcNow(services);
}
